package com.example.netops;

import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

/** Database Tracker: suc khoe, dung luong, ket noi, cache hit (do that trong container) + nut Trigger Backup. */
public class DatabaseFragment extends DbBaseFragment {
    private boolean busy;
    private String shownErr;

    @Override protected int layout() { return R.layout.fragment_database; }
    @Override protected int tabIndex() { return 0; }
    @Override protected String subtitle(Models.DbInfo db) { return (db.version == null || db.version.isEmpty() ? db.name : db.version) + " · " + db.serverName; }

    @Override protected void init() {
        super.init();
        every(15_000, this::reloadDbs);   // backend cache 15 giây
        tap(R.id.dbt_btn, this::trigger);
    }

    @Override protected void bind(final Models.DbInfo db) {
        int hc = "HEALTHY".equals(db.health) ? C.GREEN : "SLOW".equals(db.health) ? C.AMBER : C.RED;
        TextView chip = v(R.id.db_health);
        chip.setText("● " + db.health);
        chip.setTextColor(hc);
        chip.setBackground(UI.rect(UI.alpha(hc, 0.14f), 0, 0, 99));
        if (db.error != null && !db.error.isEmpty() && "DOWN".equals(db.health) && !db.error.equals(shownErr)) {
            shownErr = db.error;                       // chỉ báo 1 lần, không lặp mỗi 15 giây
            Store.say(db.name + ": " + db.error);
        }

        int storage = (int) Math.round(db.diskPct);
        int conn = db.maxConnections > 0 ? (int) Math.round(100.0 * db.connections / db.maxConnections) : 0;
        int hit = (int) Math.round(db.cacheHit);
        ring(R.id.rc0_ring, R.id.rc0_pct, R.id.rc0_lbl, R.id.rc0_sub, I18n.t("Storage"), storage,
                "DB " + db.size + " · " + Math.round(db.diskUsedGb) + "/" + Math.round(db.diskTotalGb) + " GB", C.CYAN);
        ring(R.id.rc1_ring, R.id.rc1_pct, R.id.rc1_lbl, R.id.rc1_sub, I18n.t("Connections"), Math.max(conn, db.connections > 0 ? 1 : 0),
                db.connections + " / " + db.maxConnections, C.VIOLET);
        ring(R.id.rc2_ring, R.id.rc2_pct, R.id.rc2_lbl, R.id.rc2_sub, "Cache hit", hit,
                db.latencyMs + " ms · " + db.transactions + " tx", C.GREEN);

        ((TextView) v(R.id.dbt_engine)).setText(db.version == null || db.version.isEmpty() ? db.engine : db.version);
        ((TextView) v(R.id.dbt_last)).setText(db.backupRunning ? "running…"
                : db.lastBackup == null ? "never" : Fmt.day(db.lastBackup.startedAt) + " · " + db.lastBackup.size);
        ((TextView) v(R.id.dbt_rep_lbl)).setText(I18n.t("Next backup"));
        ((TextView) v(R.id.dbt_rep)).setText(db.schedule == null || !db.schedule.enabled ? I18n.t("schedule off")
                : Fmt.day(db.schedule.nextRunAt) + " · " + storageName(db.schedule.storage));

        styleBtn(v(R.id.dbt_btn), "database", C.CYAN, db.backupRunning ? I18n.t("Backup running…") : I18n.t("Trigger Backup"), !db.backupRunning, 16);
    }

    private void trigger() {
        final Models.DbInfo db = db();
        if (db == null || busy || db.backupRunning) return;
        if (!Session.canOperate()) { Store.say(I18n.t("Vai trò Viewer không được backup")); return; }
        busy = true;
        styleBtn(v(R.id.dbt_btn), "check", C.GREEN, I18n.t("Backup queued…"), false, 16);
        Net.call(this, ApiClient.get().triggerBackup(db.key, new Models.TriggerRequest(null, null)), (Models.TriggerResp r) -> {
            busy = false;
            Store.say(r != null && r.message != null ? r.message : I18n.t("Backup started"));
            reloadDbs();
        }, (code, msg) -> { busy = false; Store.say(msg); reloadDbs(); });
    }

    private void ring(int ringId, int pctId, int lblId, int subId, String label, int pct, String sub, int color) {
        RingView r = v(ringId);
        r.setColor(color);
        r.setProgress(Math.min(1f, pct / 100f));
        ((TextView) v(pctId)).setText(pct + "%");
        ((TextView) v(lblId)).setText(label);
        ((TextView) v(subId)).setText(sub);
    }
}
