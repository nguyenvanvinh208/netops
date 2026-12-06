package com.example.netops;

import android.view.View;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;

/** Danh sach canh bao that (GET api/Alerts) + loi tat sang lich su Auto-healing. Cap nhat ngay khi co canh bao moi (SignalR). */
public class AlertsFragment extends BaseFragment {
    private static final String[] FILTERS = {"all", "critical", "resolved"};
    private int f = 0;
    private Models.AlertsResp data;
    private Models.HealingResp heal;

    @Override protected int layout() { return R.layout.fragment_alerts; }

    @Override protected void init() {
        render();
        load();
        listen("alert", p -> load());
        listen("healing", p -> loadHealing());
        every(Store.pollMs() * 3, () -> { if (!com.example.netops.net.Realtime.get().isConnected()) load(); });
    }

    private void load() {
        final int filter = f;
        Net.call(this, ApiClient.get().alerts(FILTERS[filter], 50), (Models.AlertsResp r) -> {
            if (filter != f) return;
            data = r;
            act().setAlertDot(r.active > 0);
            render();
        });
        loadHealing();
    }

    private void loadHealing() {
        Net.call(this, ApiClient.get().healing(1), (Models.HealingResp r) -> { heal = r; render(); });
    }

    private void render() {
        String sub;
        if (data == null) sub = "loading…";
        else if (f == 0) sub = data.active + I18n.t(" active incidents · live");
        else if (f == 1) sub = data.critical + I18n.t(" critical incidents · live");
        else sub = data.resolved24h + I18n.t(" resolved in the last 24h");
        ((TextView) v(R.id.hdr_sub)).setText(sub);
        UI.chips((LinearLayout) v(R.id.chips_al), new String[]{I18n.t("All events"), I18n.t("Critical"), I18n.t("Resolved")}, f, false,
                i -> { f = i; data = null; render(); load(); });

        LinearLayout list = v(R.id.al_list);
        list.removeAllViews();

        // lối tắt: lịch sử auto-healing
        if (f == 0 && heal != null) {
            View it = UI.inflate(list, R.layout.item_alert);
            it.setBackground(UI.rect(C.CARD, C.STROKE, 1, 20));
            UI.tint(it.findViewById(R.id.al_tile), C.CYAN, 14);
            UI.icon((ImageView) it.findViewById(R.id.al_icon), "zap", C.CYAN);
            ((TextView) it.findViewById(R.id.al_title)).setText("Auto-healing · " + heal.today + I18n.t(" recoveries today"));
            String last = heal.items != null && !heal.items.isEmpty() ? heal.items.get(0).message : I18n.t("No automatic recovery yet");
            ((TextView) it.findViewById(R.id.al_sub)).setText(last);
            ((TextView) it.findViewById(R.id.al_time)).setText(heal.items != null && !heal.items.isEmpty() ? Fmt.ago(heal.items.get(0).createdAt) : "");
            it.setOnClickListener(x -> nav().go("healing"));
            list.addView(it);
        }

        if (data == null || data.items == null) return;
        if (data.items.isEmpty()) {
            View it = UI.inflate(list, R.layout.item_alert);
            it.setBackground(UI.rect(C.CARD, UI.alpha(C.GREEN, 0.4f), 1, 20));
            UI.tint(it.findViewById(R.id.al_tile), C.GREEN, 14);
            UI.icon((ImageView) it.findViewById(R.id.al_icon), "check", C.GREEN);
            ((TextView) it.findViewById(R.id.al_title)).setText(f == 2 ? I18n.t("No resolved incidents") : I18n.t("All systems normal"));
            ((TextView) it.findViewById(R.id.al_sub)).setText(I18n.t("No alerts match this filter"));
            ((TextView) it.findViewById(R.id.al_time)).setText("");
            list.addView(it);
            return;
        }
        for (final Models.AlertDto a : data.items) {
            int col = !a.active() ? C.GREEN : a.critical() ? C.RED : C.AMBER;
            String icon = !a.active() ? "check" : iconOf(a.kind);
            View it = UI.inflate(list, R.layout.item_alert);
            it.setBackground(UI.rect(C.CARD, a.active() && a.critical() ? UI.alpha(C.RED, 0.5f) : C.STROKE, 1, 20));
            UI.tint(it.findViewById(R.id.al_tile), col, 14);
            UI.icon((ImageView) it.findViewById(R.id.al_icon), icon, col);
            ((TextView) it.findViewById(R.id.al_title)).setText(a.active() ? a.title : a.title + I18n.t(" · resolved"));
            String where = (a.container != null ? Data.prettyName(a.container, null) + " · " : "") + (a.serverName != null ? a.serverName : "");
            ((TextView) it.findViewById(R.id.al_sub)).setText(where);
            ((TextView) it.findViewById(R.id.al_time)).setText(Fmt.ago(a.active() ? a.createdAt : a.resolvedAt));
            it.setOnClickListener(x -> nav().go("alertdetail", String.valueOf(a.id)));
            list.addView(it);
        }
    }

    static String iconOf(String kind) {
        if (kind == null) return "warn";
        switch (kind) {
            case "cpu": return "cpu";
            case "ram": return "cpu";
            case "disk": return "hdd";
            case "server_offline": return "server";
            case "heal_failed": return "restart";
            default: return "warn";
        }
    }
}
