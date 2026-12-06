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
        boolean en = I18n.isEn();
        switch (k) {
            case "cpu": return en ? "Peak CPU" : "CPU cao nhất";
            case "ram": return en ? "Peak RAM" : "RAM cao nhất";
            case "disk": return "Disk";
            case "server_offline": return "SSH";
            default: return en ? "State" : "Trạng thái";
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
        boolean en = I18n.isEn();
        boolean serverAlert = a.container == null;
        // cảnh báo của server: ô giữa hiện mức đo hiện tại thay cho "số lần restart" (chỉ có nghĩa với container)
        String midLabel = serverAlert ? (en ? "Now" : "Hiện tại") : (en ? "Restarts" : "Số lần restart");
        String midVal = serverAlert ? (!a.active() ? "OK" : a.value != null ? Math.round(a.value) + "%" : "DOWN")
                : String.valueOf(d.restarts);
        String[] labels = {kindLabel(a.kind), midLabel, a.active() ? (en ? "Ongoing" : "Đang kéo dài") : (en ? "Duration" : "Kéo dài")};
        String[] vals = {v0, midVal, Fmt.span(a.durationSeconds)};
        int[] cols = {sevCol, !serverAlert && d.restarts > 0 ? C.AMBER : serverAlert && !a.active() ? C.GREEN : C.TEXT, C.TEXT};
        ((TextView) v(R.id.ad_logs_title)).setText(serverAlert
                ? (en ? "MEASUREMENTS AROUND THE INCIDENT" : "SỐ ĐO QUANH THỜI ĐIỂM SỰ CỐ")
                : (en ? "CONTAINER LOGS" : "LOG CỦA CONTAINER"));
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
            else if (line.matches("^\\[\\d{2}:\\d{2}:\\d{2}\\] .*")) line = utcToLocal(line);   // "[13:33:32] cpu=…" (giờ UTC) -> giờ máy
            String u = line.toUpperCase();
            t.setText(line.replace("  ", "  "));
            t.setTextColor(u.contains("ERROR") || u.contains("FATAL") || u.contains("EXCEPTION") ? C.RED
                    : u.contains("WARN") ? C.AMBER : C.MUTED);
        }
        ((TextView) ((android.view.ViewGroup) v(R.id.ad_ignore)).getChildAt(0)).setText(
                a.acknowledgedAt != null ? I18n.t("Acknowledged") : I18n.t("Acknowledge"));
    }

    /** Dòng số đo từ server ghi giờ UTC "[HH:mm:ss]" -> đổi sang giờ điện thoại để khớp với giờ ở tiêu đề. */
    private static String utcToLocal(String line) {
        try {
            java.time.LocalTime t = java.time.LocalTime.parse(line.substring(1, 9));
            java.time.LocalTime loc = java.time.ZonedDateTime.of(java.time.LocalDate.now(java.time.ZoneOffset.UTC), t, java.time.ZoneOffset.UTC)
                    .withZoneSameInstant(java.time.ZoneId.systemDefault()).toLocalTime();
            return "[" + loc.format(java.time.format.DateTimeFormatter.ofPattern("HH:mm:ss")) + "]" + line.substring(10);
        } catch (Exception e) { return line; }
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
