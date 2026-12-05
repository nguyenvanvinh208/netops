package com.example.netops;

import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

import java.util.Locale;

/** Cai dat app: luu len server theo tai khoan (PUT api/Profile/settings); nguong auto-healing doc tu GET api/Healing/rules. */
public class SettingsFragment extends BaseFragment {
    @Override protected int layout() { return R.layout.fragment_settings; }

    @Override protected void init() {
        NetToggle n = v(R.id.st_notif);   // chế độ sáng/tối đã chuyển sang màn Hồ sơ
        n.setChecked(Store.notif);
        n.setOnChange(c -> {
            Store.notif = c;
            save();
            AlertService.setEnabled(requireContext().getApplicationContext(), c);
            if (c) askBackgroundAllowed();
        });
        pollChips();

        Net.call(this, ApiClient.get().me(), (Models.Profile p) -> {
            if (p == null || p.settings == null) return;
            Session.profile = p;
            applyFrom(p.settings);
            n.setChecked(Store.notif);
                    pollChips();
        });
        Net.call(this, ApiClient.get().healingRules(), (Models.Rules r) -> {
            if (r == null) return;
            ((TextView) v(R.id.st_cpu_t)).setText(String.format(Locale.US, "CPU  >  %.0f%%", r.cpuThreshold));
            ((TextView) v(R.id.st_ram_t)).setText(String.format(Locale.US, "RAM  >  %.0f%%", r.ramThreshold));
        });
    }

    /** Máy hay "tối ưu pin" sẽ ngắt kết nối nền: xin bỏ tối ưu pin cho NetOps để cảnh báo tới đều. */
    private void askBackgroundAllowed() {
        android.os.PowerManager pm = (android.os.PowerManager) requireContext().getSystemService(android.content.Context.POWER_SERVICE);
        String pkg = requireContext().getPackageName();
        if (pm == null || pm.isIgnoringBatteryOptimizations(pkg)) return;
        ConfirmDialog.generic(act(), I18n.t("Cho NetOps chạy nền?"),
                I18n.t("Để nhận cảnh báo khi đóng app mà không dùng Firebase, NetOps giữ một kết nối nền. Hãy cho phép bỏ tối ưu pin, nếu không máy có thể ngắt kết nối khi màn hình tắt."),
                I18n.t("Có thể đổi lại trong Cài đặt > Pin"), "bell", () -> {
                    try {
                        startActivity(new android.content.Intent(android.provider.Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS,
                                android.net.Uri.parse("package:" + pkg)));
                    } catch (Exception e) {
                        startActivity(new android.content.Intent(android.provider.Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS));
                    }
                });
    }

    static void applyFrom(Models.UserSettings s) {
        Store.notif = s.notifyEnabled;
        // darkMode: lưu trên máy (Theme.java) để áp dụng ngay từ lúc mở app, không lấy từ server
        Store.poll = Store.pollIndex(s.pollSeconds);
    }

    private void pollChips() {
        UI.chips((LinearLayout) v(R.id.st_poll), new String[]{"5s", "15s", "30s", "60s"}, Store.poll, false,
                i -> { Store.poll = i; pollChips(); save(); });
    }

    static void saveToServer(BaseFragment f) {
        Models.SettingsRequest r = new Models.SettingsRequest();
        r.pollSeconds = Store.POLL_SECONDS[Store.poll];
        r.notifyEnabled = Store.notif;
        r.darkMode = Store.darkMode;
        r.biometric = Store.faceId;
        Net.call(f, ApiClient.get().saveSettings(r), (Models.Profile p) -> { if (p != null) Session.profile = p; });
    }

    private void save() {
        Models.SettingsRequest r = new Models.SettingsRequest();
        r.pollSeconds = Store.POLL_SECONDS[Store.poll];
        r.notifyEnabled = Store.notif;
        r.darkMode = Store.darkMode;
        r.biometric = Store.faceId;
        Net.call(this, ApiClient.get().saveSettings(r), (Models.Profile p) -> { if (p != null) Session.profile = p; });
    }
}
