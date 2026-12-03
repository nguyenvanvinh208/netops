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
        NetToggle n = v(R.id.st_notif), d = v(R.id.st_dark), f = v(R.id.st_face);
        n.setChecked(Store.notif);
        d.setChecked(Store.darkMode);
        f.setChecked(Store.faceId);
        n.setOnChange(c -> { Store.notif = c; save(); });
        d.setOnChange(c -> { Store.darkMode = c; save(); });
        f.setOnChange(c -> { Store.faceId = c; save(); });
        pollChips();

        Net.call(this, ApiClient.get().me(), (Models.Profile p) -> {
            if (p == null || p.settings == null) return;
            Session.profile = p;
            applyFrom(p.settings);
            n.setChecked(Store.notif);
            d.setChecked(Store.darkMode);
            f.setChecked(Store.faceId);
            pollChips();
        });
        Net.call(this, ApiClient.get().healingRules(), (Models.Rules r) -> {
            if (r == null) return;
            ((TextView) v(R.id.st_cpu_t)).setText(String.format(Locale.US, "CPU  >  %.0f%%", r.cpuThreshold));
            ((TextView) v(R.id.st_ram_t)).setText(String.format(Locale.US, "RAM  >  %.0f%%", r.ramThreshold));
        });
    }

    static void applyFrom(Models.UserSettings s) {
        Store.notif = s.notifyEnabled;
        Store.darkMode = s.darkMode;
        Store.faceId = s.biometric;
        Store.poll = Store.pollIndex(s.pollSeconds);
    }

    private void pollChips() {
        UI.chips((LinearLayout) v(R.id.st_poll), new String[]{"5s", "15s", "30s", "60s"}, Store.poll, false,
                i -> { Store.poll = i; pollChips(); save(); });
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
