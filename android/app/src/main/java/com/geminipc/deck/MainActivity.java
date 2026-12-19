package com.geminipc.deck;

import android.Manifest;
import android.annotation.SuppressLint;
import android.app.Activity;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.webkit.CookieManager;
import android.webkit.PermissionRequest;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;

/**
 * Gemini Deck: a full-screen, always-on window onto the Gemini PC Companion's mini display.
 * It only ever loads the companion on this phone's own USB link (localhost) or an address on the home
 * network that the user typed. The microphone is used only when the display asks for it (tap to talk or
 * a wake word the user turned on), and Android shows its own prompt the first time.
 */
public class MainActivity extends Activity {
    private static final String DEFAULT_URL = "http://localhost:8787/display/";
    private WebView web;
    private SharedPreferences prefs;
    private PermissionRequest pendingMic;
    private final Handler handler = new Handler(Looper.getMainLooper());

    @SuppressLint("SetJavaScriptEnabled")
    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        prefs = getSharedPreferences("deck", MODE_PRIVATE);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        web = new WebView(this);
        web.setBackgroundColor(Color.BLACK);
        setContentView(web);
        // Software rendering: avoids the WebView GPU thread crash (SIGTRAP in Chrome_InProcGp)
        // that closes the display on some phones after a few minutes.
        web.setLayerType(View.LAYER_TYPE_SOFTWARE, null);
        fullscreen();

        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setMediaPlaybackRequiresUserGesture(false);
        s.setUserAgentString(s.getUserAgentString() + " GeminiDeck/1");
        CookieManager.getInstance().setAcceptCookie(true);

        web.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView v, WebResourceRequest r) {
                Uri u = r.getUrl();
                if (allowed(u)) return false;
                startActivity(new Intent(Intent.ACTION_VIEW, u)); // anything else opens in the browser
                return true;
            }

            @Override
            public void onReceivedError(WebView v, WebResourceRequest r, WebResourceError e) {
                if (r.isForMainFrame()) showOffline();
            }

            @Override
            public void onPageFinished(WebView v, String url) {
                if (url.startsWith("http")) prefs.edit().putString("last", url.replaceAll("/pair\\?.*", "/display/")).apply();
            }
        });
        web.setWebChromeClient(new WebChromeClient() {
            @Override
            public void onPermissionRequest(PermissionRequest req) {
                handler.post(() -> {
                    boolean audioOnly = true;
                    for (String r : req.getResources()) if (!PermissionRequest.RESOURCE_AUDIO_CAPTURE.equals(r)) audioOnly = false;
                    if (!audioOnly || !allowed(req.getOrigin())) { req.deny(); return; }
                    if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) req.grant(req.getResources());
                    else { pendingMic = req; requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO}, 1); }
                });
            }
        });
        web.addJavascriptInterface(new Bridge(), "GeminiDeck");
        load(getIntent());
    }

    /** Only the companion: this phone (USB link) or a private home-network address. */
    private boolean allowed(Uri u) {
        if (u == null || !"http".equals(u.getScheme()) && !"https".equals(u.getScheme())) return false;
        String h = u.getHost() == null ? "" : u.getHost();
        return h.equals("localhost") || h.equals("127.0.0.1") || h.startsWith("192.168.") || h.startsWith("10.")
            || h.matches("172\\.(1[6-9]|2\\d|3[01])\\..*");
    }

    private void load(Intent i) {
        Uri d = i == null ? null : i.getData();
        String url = d != null && allowed(d) ? d.toString() : prefs.getString("last", DEFAULT_URL);
        web.loadUrl(url);
    }

    @Override
    protected void onNewIntent(Intent i) { super.onNewIntent(i); load(i); }

    private void showOffline() {
        String last = prefs.getString("last", DEFAULT_URL);
        String html = "<html><body style='background:#0b0b0d;color:#e6e6ea;font-family:sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0'>"
            + "<div style='max-width:560px;padding:24px'><h2 style='color:#e0303a;margin:0 0 8px'>Can't reach the PC</h2>"
            + "<p style='color:#9a9aa3;line-height:1.5'>Make sure Gemini PC Companion is running. With a USB cable, press <b>Set up phone</b> in the PC app (Deck control). Over Wi-Fi, type the PC's address from that page:</p>"
            + "<input id=u style='width:100%;padding:12px;font-size:18px;background:#16161a;color:#fff;border:1px solid #333;border-radius:8px' value='" + last.replace("'", "") + "'>"
            + "<div style='margin-top:12px;display:flex;gap:10px'><button onclick='GeminiDeck.open(document.getElementById(\"u\").value)' style='padding:12px 20px;font-size:16px;background:#e0303a;color:#fff;border:0;border-radius:8px'>Connect</button>"
            + "<button onclick='GeminiDeck.open(\"" + DEFAULT_URL + "\")' style='padding:12px 20px;font-size:16px;background:#222;color:#fff;border:0;border-radius:8px'>Use USB cable</button></div></div></body></html>";
        web.loadDataWithBaseURL("about:blank", html, "text/html", "utf-8", null);
        handler.removeCallbacksAndMessages("retry");
        handler.postAtTime(() -> { if ("about:blank".equals(web.getUrl())) web.loadUrl(last); }, "retry", android.os.SystemClock.uptimeMillis() + 15000);
    }

    private class Bridge {
        @android.webkit.JavascriptInterface
        public void open(String url) {
            handler.post(() -> {
                String u = url.trim();
                if (!u.startsWith("http")) u = "http://" + u;
                Uri parsed = Uri.parse(u);
                if (parsed.getPath() == null || parsed.getPath().length() <= 1) u = u.replaceAll("/$", "") + (parsed.getPort() < 0 ? ":8787" : "") + "/display/";
                if (allowed(Uri.parse(u))) web.loadUrl(u);
            });
        }
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] perms, int[] res) {
        if (pendingMic == null) return;
        if (res.length > 0 && res[0] == PackageManager.PERMISSION_GRANTED) pendingMic.grant(pendingMic.getResources());
        else pendingMic.deny();
        pendingMic = null;
    }

    private void fullscreen() {
        if (Build.VERSION.SDK_INT >= 30) {
            WindowInsetsController c = getWindow().getInsetsController();
            if (c != null) {
                c.hide(WindowInsets.Type.statusBars() | WindowInsets.Type.navigationBars());
                c.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
            }
        } else {
            getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY | View.SYSTEM_UI_FLAG_FULLSCREEN
                | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION | View.SYSTEM_UI_FLAG_LAYOUT_STABLE);
        }
    }

    @Override
    public void onWindowFocusChanged(boolean focus) { super.onWindowFocusChanged(focus); if (focus) fullscreen(); }

    @Override
    public void onBackPressed() { if (web.canGoBack()) web.goBack(); }
}
