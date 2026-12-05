package com.example.netops;

import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.AuthModels;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

import java.util.List;

/** Chi tiet 1 canh bao (GET api/Alerts/{id}): so do luc xay ra, so lan auto-heal, log gan nhat. arg = id. */
public class AlertDetailFragment extends BaseFragment {
    private int id;
    private Models.AlertDetail d;

    @Override protected int layout() { return R.layout.fragment_alertdetail; }

    @Override protected void init() {
        try { id = Integer.parseInt(arg()); } catch (Exception e) { id = 0; }
        ((TextView) v(R.id.hdr_sub)).setText("Incident #" + id);
        ((TextView) v(R.id.ad_title)).setText(I18n.t("Loading…"));
        tap(R.id.ad_fix, this::fix);
        tap(R.id.ad_ignore, this::ack);
        load();
        listen("alert", p -> load());
    }

    private void load() {
        Net.call(this, ApiClient.get().alert(id), (Models.AlertDetail r) -> {
            if (r == null || r.alert == null) return;
            d = r;
            render();
        });
    }

    private static String kindLabel(String k) {
        if (k == null) return I18n.t("Value");
        switch (k) {
            case "cpu": return "CPU peak";
            case "ram": return "RAM peak";
            case "disk": return "Disk";
            case "server_offline": return "SSH";
            default: return I18n.t("State");
        }
    }

    private void render() {
        Models.AlertDto a = d.alert;
        int sevCol = !a.active() ? C.GREEN : a.critical() ? C.RED : C.AMBER;
        TextView sev = v(R.id.ad_sev);
        sev.setText(!a.active() ? I18n.t("RESOLVED") : a.severity.toUpperCase());
        sev.setTextColor(sevCol);
        sev.setBackground(UI.rect(UI.alpha(sevCol, 0.14f), 0, 0, 99));
        ((TextView) v(R.id.ad_title)).setText(a.title);
        String where = (a.container != null ? Data.prettyName(a.container, null) + " · " : "")
                + (a.serverName != null ? a.serverName : "") + " · " + Fmt.time(a.createdAt);
        ((TextView) v(R.id.ad_where)).setText(where);

        String v0 = a.peakValue != null ? Math.round(a.peakValue) + "%" : a.value != null ? Math.round(a.value) + "%"
                : "server_offline".equals(a.kind) ? "DOWN" : a.active() ? "DOWN" : "OK";
        String[] labels = {kindLabel(a.kind), I18n.t("Restarts"), a.active() ? I18n.t("Ongoing") : I18n.t("Downtime")};
        String[] vals = {v0, String.valueOf(d.restarts), Fmt.span(a.durationSeconds)};
        int[] cols = {sevCol, d.restarts > 0 ? C.AMBER : C.TEXT, C.TEXT};
        int[] lid = {R.id.ad_l0, R.id.ad_l1, R.id.ad_l2}, vid = {R.id.ad_v0, R.id.ad_v1, R.id.ad_v2};
        for (int i = 0; i < 3; i++) {
            ((TextView) v(lid[i])).setText(labels[i]);
            TextView t = v(vid[i]);
            t.setText(vals[i]);
            t.setTextColor(cols[i]);
        }

        // 5 dòng log cuối (hoặc mẫu CPU/RAM nếu là cảnh báo của server)
        List<String> logs = d.logs;
        int[] ids = {R.id.ad_log0, R.id.ad_log1, R.id.ad_log2, R.id.ad_log3, R.id.ad_log4};
        int start = logs == null ? 0 : Math.max(0, logs.size() - 5);
        for (int i = 0; i < 5; i++) {
            TextView t = v(ids[i]);
            int k = start + i;
            String line = logs != null && k < logs.size() ? logs.get(k) : (i == 0 && (logs == null || logs.isEmpty()) ? a.message : "");
            if (line.length() > 31 && line.charAt(4) == '-' && line.charAt(10) == 'T' && line.indexOf(' ') > 0)
                line = "[" + Fmt.time(line.substring(0, line.indexOf(' '))) + "] " + line.substring(line.indexOf(' ') + 1);
            String u = line.toUpperCase();
            t.setText(line.replace("  ", "  "));
            t.setTextColor(u.contains("ERROR") || u.contains("FATAL") || u.contains("EXCEPTION") ? C.RED
                    : u.contains("WARN") ? C.AMBER : C.MUTED);
        }
        ((TextView) ((android.view.ViewGroup) v(R.id.ad_ignore)).getChildAt(0)).setText(
                a.acknowledgedAt != null ? I18n.t("Acknowledged") : I18n.t("Acknowledge"));
    }

    private void fix() {
        if (d == null) return;
        Models.AlertDto a = d.alert;
        if (a.container != null) nav().go("terminal", a.serverId + "/" + a.container);   // container: mở log trực tiếp
        else nav().go("server", String.valueOf(a.serverId));
    }

    private void ack() {
        if (d == null) return;
        if (!Session.canOperate()) { nav().back(); return; }
        Net.call(this, ApiClient.get().ackAlert(id), (AuthModels.Msg m) -> {
            Store.say(m != null && m.message != null ? m.message : I18n.t("Acknowledged"));
            nav().back();
        });
    }
}
