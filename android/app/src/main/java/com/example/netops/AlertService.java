package com.example.netops;

import android.Manifest;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.content.pm.ServiceInfo;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;

import androidx.core.app.NotificationCompat;
import androidx.core.app.NotificationManagerCompat;
import androidx.core.content.ContextCompat;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Realtime;
import com.example.netops.net.Session;
import com.google.gson.Gson;
import com.google.gson.JsonElement;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

import retrofit2.Response;

/**
 * Nhận cảnh báo khi app đang đóng – KHÔNG dùng Firebase.
 * Một Foreground Service giữ kết nối SignalR (WebSocket) sẵn có của app tới backend:
 *  - sự kiện "alert"  -> thông báo (nghiêm trọng: kênh ưu tiên cao; Viewer chỉ nhận nghiêm trọng)
 *  - sự kiện "infra"  -> thông báo đề xuất cần duyệt (Admin) và kết quả thao tác tự động
 *  - sự kiện "metrics"-> cập nhật dòng thông báo cố định "3/3 server online"
 * Mất mạng: Realtime tự kết nối lại (2s, 4s… tối đa 30s); nối lại xong và mỗi 5 phút gọi API lấy cảnh báo bị lỡ.
 * Bấm thông báo -> mở đúng màn chi tiết. Khởi động lại máy -> BootReceiver bật lại dịch vụ.
 */
public class AlertService extends Service {
    private static final String CH_MONITOR = "netops_monitor", CH_CRITICAL = "netops_critical",
            CH_WARNING = "netops_warning", CH_INFRA = "netops_infra";
    private static final int ID_ONGOING = 1;
    private static final String PREFS = "netops_notify";
    private static final long CATCH_UP_MS = 5 * 60_000L;

    private final Handler main = new Handler(Looper.getMainLooper());
    private final Gson gson = new Gson();
    private final Set<String> seenInfra = new HashSet<>();
    private boolean started, listening;
    private String ongoingText = I18n.t("Đang kết nối tới máy chủ…");

    private final Realtime.Listener onAlert = this::onAlert;
    private final Realtime.Listener onInfra = this::onInfra;
    private final Realtime.Listener onMetrics = this::onMetrics;
    private final Realtime.StateListener onState = connected -> {
        if (!connected) setOngoing(I18n.t("Mất kết nối, đang thử lại…"));
        else { setOngoing(I18n.t("Đang theo dõi cảnh báo")); catchUp(); }
    };
    private final Runnable periodic = new Runnable() {
        @Override public void run() { catchUp(); main.postDelayed(this, CATCH_UP_MS); }
    };

    // ------------------------------------------------------------------ bật / tắt từ app
    static SharedPreferences prefs(Context c) { return c.getSharedPreferences(PREFS, MODE_PRIVATE); }
    public static boolean enabled(Context c) { return prefs(c).getBoolean("enabled", true); }

    public static void setEnabled(Context c, boolean on) {
        prefs(c).edit().putBoolean("enabled", on).apply();
        if (on) start(c); else stop(c);
    }

    public static void start(Context c) {
        if (!enabled(c)) return;
        try { ContextCompat.startForegroundService(c, new Intent(c, AlertService.class)); }
        catch (Exception ignored) { /* Android chặn bật dịch vụ nền lúc này: lần mở app sau sẽ bật lại */ }
    }

    public static void stop(Context c) { c.stopService(new Intent(c, AlertService.class)); }

    // ------------------------------------------------------------------ vòng đời
    @Override public IBinder onBind(Intent intent) { return null; }

    @Override public void onCreate() {
        super.onCreate();
        I18n.init(this);
        createChannels(this);
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        Notification n = ongoing();
        if (Build.VERSION.SDK_INT >= 34) startForeground(ID_ONGOING, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
        else startForeground(ID_ONGOING, n);
        if (!started) { started = true; Session.init(this); bootstrap(); }
        return START_STICKY;                                   // hệ thống giết vì thiếu RAM -> tự chạy lại
    }

    @Override public void onDestroy() {
        main.removeCallbacksAndMessages(null);
        if (listening) {
            Realtime rt = Realtime.get();
            rt.off("alert", onAlert); rt.off("infra", onInfra); rt.off("metrics", onMetrics); rt.offState(onState);
        }
        super.onDestroy();
    }

    /** App bị tắt hẳn rồi dịch vụ tự chạy lại: JWT trong RAM đã mất -> đổi refresh token lấy JWT mới. */
    private void bootstrap() {
        new Thread(() -> {
            try {
                if (Session.token == null && (!Session.hasSaved() || !ApiClient.refreshNow())) { main.post(this::needLogin); return; }
                if (Session.profile == null) {
                    Response<Models.Profile> r = ApiClient.get().me().execute();
                    if (r.isSuccessful()) Session.profile = r.body();
                }
            } catch (Exception e) {                             // mất mạng: thử lại sau 30 giây
                main.postDelayed(this::bootstrap, 30_000);
                return;
            }
            main.post(this::listen);
        }).start();
    }

    private void listen() {
        if (listening) return;
        listening = true;
        Realtime rt = Realtime.get();
        rt.on("alert", onAlert);
        rt.on("infra", onInfra);
        rt.on("metrics", onMetrics);
        rt.onState(onState);
        rt.start();
        if (rt.isConnected()) onState.changed(true);
        main.postDelayed(periodic, CATCH_UP_MS);
    }

    private void needLogin() {
        post(CH_WARNING, 9, I18n.t("NetOps đã ngừng nhận cảnh báo"), I18n.t("Phiên đăng nhập hết hạn. Mở app và đăng nhập lại (bật “Remember session”)."), null, null);
        stopSelf();
    }

    // ------------------------------------------------------------------ sự kiện realtime
    private void onAlert(JsonElement payload) {
        Models.AlertDto a = parse(payload, Models.AlertDto.class);
        if (a == null) return;
        if (!a.active()) { NotificationManagerCompat.from(this).cancel(1000 + a.id); return; }   // đã ổn -> gỡ thông báo
        if (a.id <= lastAlertId() || !wants(a)) return;
        setLastAlertId(a.id);
        showAlert(a);
    }

    private void onInfra(JsonElement payload) {
        Models.InfraAction a = parse(payload, Models.InfraAction.class);
        if (a == null || !seenInfra.add(a.id + ":" + a.status)) return;
        if (a.waiting() && Session.isAdmin()) {
            post(CH_INFRA, 5000 + a.id, I18n.t("Cần duyệt: ") + a.title, a.serverName + " · " + a.reason, "infra", null);
        } else if ("auto".equals(a.trigger) && ("Success".equals(a.status) || "Failed".equals(a.status))) {
            boolean ok = "Success".equals(a.status);
            post(ok ? CH_WARNING : CH_CRITICAL, 5000 + a.id, (ok ? I18n.t("Đã tự xử lý: ") : I18n.t("Tự xử lý thất bại: ")) + a.title,
                    a.serverName + (a.lastLog != null ? " · " + a.lastLog : ""), "infra", null);
        } else if ("auto".equals(a.trigger) && "Running".equals(a.status)) {
            post(CH_WARNING, 5000 + a.id, I18n.t("Đang tự xử lý: ") + a.title, a.serverName + " · " + a.reason, "infra", null);
        }
    }

    private void onMetrics(JsonElement payload) {
        Models.Overview o = parse(payload, Models.Overview.class);
        if (o == null || o.servers == null) return;
        int up = 0;
        for (Models.ServerDto s : o.servers) if (DashboardFragment.isUp(s)) up++;
        String t = up + "/" + o.servers.size() + I18n.t(" server online") + (up < o.servers.size() ? I18n.t(" · có server mất kết nối") : "");
        if (!t.equals(ongoingText)) setOngoing(t);
    }

    /** Lấy các cảnh báo phát sinh trong lúc mất kết nối (WebSocket không nhận được). */
    private void catchUp() {
        if (Session.token == null) return;
        new Thread(() -> {
            try {
                Response<Models.AlertsResp> r = ApiClient.get().alerts("active", 50).execute();
                if (!r.isSuccessful() || r.body() == null || r.body().items == null) return;
                List<Models.AlertDto> fresh = new ArrayList<>();
                int last = lastAlertId(), max = last;
                for (Models.AlertDto a : r.body().items) {
                    max = Math.max(max, a.id);
                    if (a.id > last && wants(a)) fresh.add(a);
                }
                final int newMax = max;
                main.post(() -> {
                    if (last < 0) { setLastAlertId(newMax); return; }    // lần đầu: chỉ ghi mốc, không dội thông báo cũ
                    setLastAlertId(newMax);
                    if (fresh.size() > 4) post(CH_CRITICAL, 999, fresh.size() + I18n.t(" cảnh báo mới"), I18n.t("Bấm để xem danh sách cảnh báo"), "alerts", null);
                    else for (Models.AlertDto a : fresh) showAlert(a);
                });
            } catch (Exception ignored) { }
        }).start();
    }

    // ------------------------------------------------------------------ thông báo
    /** Viewer chỉ nhận cảnh báo nghiêm trọng; Admin/Operator nhận cả cảnh báo thường. */
    private boolean wants(Models.AlertDto a) {
        return a.critical() || Session.canOperate();
    }

    private void showAlert(Models.AlertDto a) {
        String where = a.serverName + (a.container != null ? " · " + a.container : "");
        post(a.critical() ? CH_CRITICAL : CH_WARNING, 1000 + a.id, (a.critical() ? I18n.t("Nghiêm trọng: ") : I18n.t("Cảnh báo: ")) + a.title,
                where + (a.message != null ? "\n" + a.message : ""), "alertdetail", String.valueOf(a.id));
    }

    private void post(String channel, int id, String title, String text, String open, String arg) {
        if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return;
        NotificationCompat.Builder b = new NotificationCompat.Builder(this, channel)
                .setSmallIcon(R.drawable.ic_bell)
                .setContentTitle(title)
                .setContentText(text)
                .setStyle(new NotificationCompat.BigTextStyle().bigText(text))
                .setColor(CH_CRITICAL.equals(channel) ? C.RED : C.CYAN)
                .setCategory(NotificationCompat.CATEGORY_ALARM)
                .setPriority(CH_CRITICAL.equals(channel) || CH_INFRA.equals(channel) ? NotificationCompat.PRIORITY_HIGH : NotificationCompat.PRIORITY_DEFAULT)
                .setAutoCancel(true)
                .setContentIntent(openIntent(id, open, arg));
        try { NotificationManagerCompat.from(this).notify(id, b.build()); } catch (SecurityException ignored) { }
    }

    private Notification ongoing() {
        return new NotificationCompat.Builder(this, CH_MONITOR)
                .setSmallIcon(R.drawable.ic_shield)
                .setContentTitle(I18n.t("NetOps đang giám sát"))
                .setContentText(ongoingText)
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .setPriority(NotificationCompat.PRIORITY_MIN)
                .setContentIntent(openIntent(ID_ONGOING, null, null))
                .build();
    }

    private void setOngoing(String text) {
        ongoingText = text;
        try { NotificationManagerCompat.from(this).notify(ID_ONGOING, ongoing()); } catch (SecurityException ignored) { }
    }

    private PendingIntent openIntent(int req, String open, String arg) {
        Intent i = new Intent(this, MainActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        if (open != null) i.putExtra("open", open).putExtra("arg", arg);
        return PendingIntent.getActivity(this, req, i, PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
    }

    static void createChannels(Context c) {
        NotificationManager nm = c.getSystemService(NotificationManager.class);
        if (nm == null) return;
        NotificationChannel mon = new NotificationChannel(CH_MONITOR, "Giám sát nền", NotificationManager.IMPORTANCE_MIN);
        mon.setDescription(I18n.t("Thông báo cố định khi NetOps theo dõi cảnh báo lúc app đóng"));
        NotificationChannel crit = new NotificationChannel(CH_CRITICAL, "Cảnh báo nghiêm trọng", NotificationManager.IMPORTANCE_HIGH);
        crit.setDescription(I18n.t("Server mất kết nối, CPU/RAM/Disk vượt ngưỡng, tự phục hồi thất bại"));
        crit.enableVibration(true);
        NotificationChannel warn = new NotificationChannel(CH_WARNING, "Cảnh báo thường", NotificationManager.IMPORTANCE_DEFAULT);
        NotificationChannel infra = new NotificationChannel(CH_INFRA, "Hạ tầng cần duyệt", NotificationManager.IMPORTANCE_HIGH);
        infra.setDescription(I18n.t("Đề xuất đổi cỡ máy, chuyển máy GPU, dựng lại server chờ Admin duyệt"));
        nm.createNotificationChannel(mon);
        nm.createNotificationChannel(crit);
        nm.createNotificationChannel(warn);
        nm.createNotificationChannel(infra);
    }

    // ------------------------------------------------------------------ tiện ích
    private int lastAlertId() { return prefs(this).getInt("lastAlertId", -1); }
    private void setLastAlertId(int id) { if (id > lastAlertId()) prefs(this).edit().putInt("lastAlertId", id).apply(); }

    private <T> T parse(JsonElement e, Class<T> cls) {
        try { return e == null ? null : gson.fromJson(e, cls); } catch (Exception ex) { return null; }
    }
}
