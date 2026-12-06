package com.example.netops;

import android.Manifest;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.os.Build;
import android.os.Bundle;
import android.view.View;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import androidx.activity.OnBackPressedCallback;
import androidx.appcompat.app.AppCompatActivity;
import androidx.core.app.ActivityCompat;
import androidx.core.content.ContextCompat;
import androidx.core.graphics.Insets;
import androidx.core.view.ViewCompat;
import androidx.core.view.WindowCompat;
import androidx.core.view.WindowInsetsCompat;
import androidx.core.view.WindowInsetsControllerCompat;

/** Mot Activity duy nhat: chua Fragment (moi man hinh), thanh dieu huong duoi, lop phu (dialog) va toast. */
public class MainActivity extends AppCompatActivity implements Nav.Listener {
    private FrameLayout container, overlayHost, toastHost;
    private View bottomNav, toast;
    private TextView toastText;
    private LinearLayout navRow, pillWrap;
    private int topInset, bottomInset, imeInset, leftInset, rightInset;
    private boolean wantNav;
    private final Runnable hideToast = () -> toast.setVisibility(View.GONE);

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        Theme.applySaved(this);          // sáng / tối – phải trước super.onCreate
        super.onCreate(savedInstanceState);
        C.load(this);                    // bảng màu Java theo chế độ hiện tại
        I18n.init(this);                 // ngôn ngữ đã chọn (Tiếng Việt / English)
        WindowCompat.setDecorFitsSystemWindows(getWindow(), false);
        // Ve tran ca vung tai tho / camera khi xoay ngang (canh dai cua man hinh)
        if (Build.VERSION.SDK_INT >= 30) {
            getWindow().getAttributes().layoutInDisplayCutoutMode = android.view.WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS;
        } else if (Build.VERSION.SDK_INT >= 28) {
            getWindow().getAttributes().layoutInDisplayCutoutMode = android.view.WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
        }
        getWindow().setStatusBarColor(Color.TRANSPARENT);
        getWindow().setNavigationBarColor(Color.TRANSPARENT);
        if (Build.VERSION.SDK_INT >= 29) {
            getWindow().setNavigationBarContrastEnforced(false);
            getWindow().setStatusBarContrastEnforced(false);
        }
        setContentView(R.layout.activity_main);
        I18n.apply(findViewById(android.R.id.content));   // thanh menu dưới cùng

        View rootView = findViewById(R.id.root);
        WindowInsetsControllerCompat ctl = WindowCompat.getInsetsController(getWindow(), rootView);
        ctl.setAppearanceLightStatusBars(!Store.darkMode);       // icon thanh trạng thái tối khi nền sáng
        ctl.setAppearanceLightNavigationBars(!Store.darkMode);

        container = findViewById(R.id.fragment_container);
        overlayHost = findViewById(R.id.overlay_host);
        toastHost = findViewById(R.id.toast_host);
        toast = findViewById(R.id.toast);
        toastText = findViewById(R.id.toast_text);
        bottomNav = findViewById(R.id.bottom_nav);
        navRow = bottomNav.findViewById(R.id.nav_row);
        pillWrap = bottomNav.findViewById(R.id.nav_pill_wrap);
        alertDot = bottomNav.findViewById(R.id.nav_alert_dot);
        com.example.netops.net.Realtime.get().on("alert", onAlert);

        for (int i = 0; i < navRow.getChildCount(); i++) {
            final int idx = i;
            navRow.getChildAt(i).setOnClickListener(v -> Nav.get().tab(idx));
        }

        ViewCompat.setOnApplyWindowInsetsListener(rootView, (v, insets) -> {
            Insets sb = insets.getInsets(WindowInsetsCompat.Type.systemBars() | WindowInsetsCompat.Type.displayCutout());
            Insets ime = insets.getInsets(WindowInsetsCompat.Type.ime());
            topInset = sb.top;
            leftInset = sb.left;
            rightInset = sb.right;
            bottomInset = sb.bottom;
            imeInset = ime.bottom;
            updateInsets();
            return insets;
        });

        getOnBackPressedDispatcher().addCallback(this, new OnBackPressedCallback(true) {
            @Override public void handleOnBackPressed() {
                if (overlayHost.getChildCount() > 0) { overlayHost.removeViewAt(overlayHost.getChildCount() - 1); return; }
                if (!Nav.get().back()) { setEnabled(false); getOnBackPressedDispatcher().onBackPressed(); }
            }
        });

        Store.toaster = this::showToast;
        Nav.get().setListener(this);
        show(Nav.get().current());
        openFrom(getIntent());
        askNotificationPermission();
    }

    /** Bấm vào thông báo khi app đang mở (launchMode singleTop). */
    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        openFrom(intent);
    }

    /** Thông báo mang theo màn cần mở ("alertdetail" + id, "infra", "alerts"). Chưa đăng nhập xong thì để dành. */
    private void openFrom(Intent i) {
        if (i == null || i.getStringExtra("open") == null) return;
        String open = i.getStringExtra("open"), arg = i.getStringExtra("arg");
        i.removeExtra("open");
        if (com.example.netops.net.Session.token != null && com.example.netops.net.Session.profile != null) {
            if ("splash".equals(Nav.get().current().id)) Nav.get().replace("dashboard");   // app mở từ thông báo khi dịch vụ nền đã đăng nhập sẵn
            Nav.get().go(open, arg);
        } else { Store.pendingOpen = open; Store.pendingArg = arg; }
    }

    /** Android 13+: phải xin quyền mới hiện được thông báo cảnh báo. */
    private void askNotificationPermission() {
        if (Build.VERSION.SDK_INT >= 33 && AlertService.enabled(this)
                && ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            ActivityCompat.requestPermissions(this, new String[]{Manifest.permission.POST_NOTIFICATIONS}, 7);
    }

    // ------------------------------------------------------------------ chấm đỏ trên tab Cảnh báo
    // Chỉ hiện khi còn cảnh báo ĐANG MỞ (Active). Hết sự cố -> chấm tự tắt.
    private View alertDot;
    private final android.os.Handler dotTimer = new android.os.Handler(android.os.Looper.getMainLooper());
    private final com.example.netops.net.Realtime.Listener onAlert = p -> refreshAlertDot();
    private final Runnable dotTick = new Runnable() {
        @Override public void run() { refreshAlertDot(); dotTimer.postDelayed(this, 60_000); }
    };

    @Override protected void onResume() { super.onResume(); dotTimer.removeCallbacks(dotTick); dotTimer.post(dotTick); }
    @Override protected void onPause() { dotTimer.removeCallbacks(dotTick); super.onPause(); }
    @Override protected void onDestroy() { com.example.netops.net.Realtime.get().off("alert", onAlert); super.onDestroy(); }

    void refreshAlertDot() {
        if (alertDot == null || com.example.netops.net.Session.token == null) return;
        com.example.netops.net.ApiClient.get().alerts("active", 1).enqueue(new retrofit2.Callback<com.example.netops.net.Models.AlertsResp>() {
            @Override public void onResponse(retrofit2.Call<com.example.netops.net.Models.AlertsResp> c, retrofit2.Response<com.example.netops.net.Models.AlertsResp> r) {
                if (r.isSuccessful() && r.body() != null) setAlertDot(r.body().active > 0);
            }
            @Override public void onFailure(retrofit2.Call<com.example.netops.net.Models.AlertsResp> c, Throwable t) { }
        });
    }

    void setAlertDot(boolean on) { if (alertDot != null) alertDot.setVisibility(on ? View.VISIBLE : View.GONE); }

    @Override public void onNav() { show(Nav.get().current()); }

    private void show(Nav.Route r) {
        overlayHost.removeAllViews();
        getSupportFragmentManager().beginTransaction()
                .setCustomAnimations(R.anim.fade_in, R.anim.fade_out)
                .replace(R.id.fragment_container, Router.create(r))
                .commitAllowingStateLoss();
        applyNav(Router.tabOf(r.id));
    }

    private void applyNav(int tab) {
        wantNav = tab >= 0;
        for (int i = 0; i < navRow.getChildCount(); i++) {
            LinearLayout cell = (LinearLayout) navRow.getChildAt(i);
            boolean sel = i == tab;
            int col = sel ? C.CYAN : C.DIM;
            cell.setBackground(sel ? UI.rect(UI.alpha(C.CYAN, 0.12f), 0, 0, 16) : null);
            FrameLayout f = (FrameLayout) cell.getChildAt(0);
            ((ImageView) f.getChildAt(0)).setImageTintList(ColorStateList.valueOf(col));
            ((TextView) cell.getChildAt(1)).setTextColor(col);
        }
        updateInsets();
    }

    private void updateInsets() {
        boolean navVisible = wantNav && imeInset == 0;
        bottomNav.setVisibility(navVisible ? View.VISIBLE : View.GONE);
        findViewById(R.id.root).setPadding(leftInset, 0, rightInset, 0);
        pillWrap.setPadding(0, 0, 0, bottomInset);
        container.setPadding(0, topInset, 0, navVisible ? 0 : Math.max(bottomInset, imeInset));
        FrameLayout.LayoutParams lp = (FrameLayout.LayoutParams) toast.getLayoutParams();
        lp.bottomMargin = UI.dp(104) + bottomInset;
        toast.setLayoutParams(lp);
    }

    public FrameLayout overlayHost() { return overlayHost; }
    public int bottomInset() { return bottomInset; }

    public void showToast(String msg) {
        toastText.setText(msg);
        toast.setVisibility(View.VISIBLE);
        toast.removeCallbacks(hideToast);
        toast.postDelayed(hideToast, 2200);
    }
}
