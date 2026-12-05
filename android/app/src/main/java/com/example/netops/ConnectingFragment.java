package com.example.netops;

import android.animation.ObjectAnimator;
import android.view.View;
import android.view.animation.LinearInterpolator;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Realtime;
import com.example.netops.net.Session;

import okhttp3.ResponseBody;

/**
 * Ket noi that, tung buoc: (1) goi /health toi API, (2) backend SSH do cac server (overview),
 * (3) lay ho so + vai tro, (4) mo kenh SignalR. Xong het moi vao Dashboard.
 */
public class ConnectingFragment extends BaseFragment {
    private static final String[] STEPS = {
            I18n.t("Resolving API host…"), I18n.t("Establishing SSH to servers…"), I18n.t("Authenticating (JWT + RBAC)…"), I18n.t("Opening SignalR channel…")};
    private final String[] done = new String[4];
    private int step = 1;
    private boolean failed;
    private Realtime.StateListener rtl;

    @Override protected int layout() { return R.layout.fragment_connecting; }

    @Override protected void init() {
        Data.Env env = Data.ENVS[Store.env];
        ((TextView) v(R.id.cn_title)).setText(I18n.t("Connecting to ") + env.name);
        ((TextView) v(R.id.cn_sub)).setText(ApiClient.BASE_URL.replace("https://", "").replace("/", ""));
        spin(v(R.id.cn_spin));
        int[] spins = {R.id.cn_s0_spin, R.id.cn_s1_spin, R.id.cn_s2_spin, R.id.cn_s3_spin};
        for (int id : spins) spin(v(id));
        tap(R.id.cn_cancel, () -> nav().back());
        render();
        stepHealth();
    }

    @Override public void onDestroyView() {
        if (rtl != null) Realtime.get().offState(rtl);
        super.onDestroyView();
    }

    private void spin(View target) {
        ObjectAnimator a = keep(ObjectAnimator.ofFloat(target, View.ROTATION, 0f, 360f));
        a.setDuration(1100);
        a.setInterpolator(new LinearInterpolator());
        a.setRepeatCount(ObjectAnimator.INFINITE);
        a.start();
    }

    private void next(String doneText) {
        done[step - 1] = doneText;
        step++;
        render();
    }

    private void fail(String msg) {
        failed = true;
        render();
        Store.say(msg);
    }

    // (1) API sống?
    private void stepHealth() {
        final long t0 = System.currentTimeMillis();
        Net.call(this, ApiClient.plain().health(), (ResponseBody b) -> {
            next(I18n.t("API reachable · ") + (System.currentTimeMillis() - t0) + " ms");
            stepServers();
        }, (code, msg) -> fail(I18n.t("Không kết nối được API: ") + msg));
    }

    // (2) backend SSH vào từng server
    private void stepServers() {
        Net.call(this, ApiClient.get().overview(Session.bearer()), (Models.Overview o) -> {
            if (o != null) Session.overview = o;
            int online = 0, total = o == null || o.servers == null ? 0 : o.servers.size();
            if (o != null && o.servers != null) for (Models.ServerDto s : o.servers) if (DashboardFragment.isUp(s)) online++;
            next("SSH OK · " + online + "/" + total + I18n.t(" servers online"));
            stepAuth();
        }, (code, msg) -> fail(msg));
    }

    // (3) hồ sơ + vai trò
    private void stepAuth() {
        Net.call(this, ApiClient.get().me(), (Models.Profile p) -> {
            Session.profile = p;
            if (p != null && p.settings != null) SettingsFragment.applyFrom(p.settings);
            next(I18n.t("Signed in as ") + (p != null ? p.role : "user"));
            stepRealtime();
        }, (code, msg) -> fail(msg));
    }

    // (4) SignalR: chờ tối đa 6 giây, không được thì vẫn vào app (dùng chế độ hỏi định kỳ)
    private void stepRealtime() {
        if (Realtime.get().isConnected()) { next(I18n.t("Realtime connected")); finish(); return; }
        rtl = c -> { if (c && step == 4 && isAdded()) { next(I18n.t("Realtime connected")); finish(); } };
        Realtime.get().onState(rtl);
        Realtime.get().start();
        later(6000, () -> { if (step == 4) { next(I18n.t("Realtime unavailable · polling fallback")); finish(); } });
    }

    private void finish() {
        final android.content.Context app = requireContext().getApplicationContext();   // lấy trước khi màn này bị thay
        later(450, () -> {
            // nhận cảnh báo cả khi đóng app (Foreground Service + SignalR, không dùng Firebase)
            if (Store.notif) AlertService.setEnabled(app, true);
            nav().replace("dashboard");
            // đã bấm vào thông báo trước khi đăng nhập xong -> mở đúng màn đó
            if (Store.pendingOpen != null) {
                String open = Store.pendingOpen, a = Store.pendingArg;
                Store.pendingOpen = null; Store.pendingArg = null;
                nav().go(open, a);
            }
        });
    }

    private void render() {
        int[] ok = {R.id.cn_s0_ok, R.id.cn_s1_ok, R.id.cn_s2_ok, R.id.cn_s3_ok};
        int[] sp = {R.id.cn_s0_spin, R.id.cn_s1_spin, R.id.cn_s2_spin, R.id.cn_s3_spin};
        int[] dot = {R.id.cn_s0_dot, R.id.cn_s1_dot, R.id.cn_s2_dot, R.id.cn_s3_dot};
        int[] tx = {R.id.cn_s0_t, R.id.cn_s1_t, R.id.cn_s2_t, R.id.cn_s3_t};
        for (int i = 0; i < 4; i++) {
            int state = i < step - 1 ? 2 : (i == step - 1 ? (failed ? 3 : 1) : 0);
            int c = state == 2 ? C.GREEN : state == 1 ? C.CYAN : state == 3 ? C.RED : C.DIM;
            v(ok[i]).setVisibility(state == 2 ? View.VISIBLE : View.GONE);
            v(sp[i]).setVisibility(state == 1 ? View.VISIBLE : View.GONE);
            v(dot[i]).setVisibility(state == 0 || state == 3 ? View.VISIBLE : View.GONE);
            TextView t = v(tx[i]);
            t.setText(state == 2 && done[i] != null ? done[i] : state == 3 ? STEPS[i].replace("…", "") + " failed" : STEPS[i]);
            t.setTextColor(c);
        }
    }
}
