package com.example.netops;

import android.app.TimePickerDialog;
import android.view.View;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

/**
 * Cau hinh backup: nen, noi luu (Local / Azure Blob / Azure Cool), lich (Daily/Weekly/Monthly + gio UTC).
 * Moi thay doi luu ngay len server (PUT api/Databases/{key}/schedule, chi Admin). Nut "Trigger Instant DB Backup" backup ngay.
 */
public class BackupConfigFragment extends DbBaseFragment {
    private static final String[] STORAGE = {"Local", "AzureBlob", "AzureCool"};
    private static final String[] FREQ = {"Daily", "Weekly", "Monthly"};
    private static final String[][] OPTS = {
            {I18n.t("Local disk"), I18n.t("~/netops-backups on DB server · fastest restore"), "hdd"},
            {"Azure Blob", I18n.t("Hot tier · geo-redundant"), "cloud"},
            {"Azure Cool tier", I18n.t("Cheaper storage · long retention"), "snow"}};
    private final int[] OPT_COL = {C.CYAN, C.BLUE, C.VIOLET};   // không static: đọc màu theo chế độ sáng/tối hiện tại

    private Models.Schedule sched;          // bản đang sửa (copy từ server)
    private String schedKey;
    private boolean busy;

    @Override protected int layout() { return R.layout.fragment_backupcfg; }
    @Override protected int tabIndex() { return 2; }
    @Override protected String subtitle(Models.DbInfo db) { return db.name + " · schedule & storage"; }

    @Override protected void init() {
        NetToggle t = v(R.id.bc_toggle);
        t.setOnChange(c -> { if (sched != null) { sched.compress = c; save(); } });
        for (int i = 0; i < 3; i++) {
            final int idx = i;
            View o = v(new int[]{R.id.bc_o0, R.id.bc_o1, R.id.bc_o2}[i]);
            o.setOnClickListener(x -> { if (sched != null) { sched.storage = STORAGE[idx]; save(); } });
        }
        tap(R.id.bc_time, this::pickTime);
        tap(R.id.bc_btn, this::instant);
        super.init();
    }

    @Override protected void onDbChanged() { sched = null; }

    @Override protected void bind(final Models.DbInfo db) {
        if (sched == null || !db.key.equals(schedKey)) {
            schedKey = db.key;
            sched = copy(db.schedule, db.key);
        }
        ((NetToggle) v(R.id.bc_toggle)).setChecked(sched.compress);
        ((TextView) v(R.id.bc_sub)).setText(sched.compress
                ? ("sqlserver".equals(db.engine) ? "BACKUP ... WITH COMPRESSION" : "pg_dump -Fc -Z6 (built-in compression)")
                : I18n.t("No compression"));

        int sel = indexOf(STORAGE, sched.storage, 1);
        int[] rows = {R.id.bc_o0, R.id.bc_o1, R.id.bc_o2}, tiles = {R.id.bc_o0_tile, R.id.bc_o1_tile, R.id.bc_o2_tile};
        int[] icons = {R.id.bc_o0_icon, R.id.bc_o1_icon, R.id.bc_o2_icon}, ts = {R.id.bc_o0_t, R.id.bc_o1_t, R.id.bc_o2_t};
        int[] ss = {R.id.bc_o0_s, R.id.bc_o1_s, R.id.bc_o2_s}, chk = {R.id.bc_o0_chk, R.id.bc_o1_chk, R.id.bc_o2_chk};
        int[] chkIcon = {R.id.bc_o0_chkicon, R.id.bc_o1_chkicon, R.id.bc_o2_chkicon};
        for (int i = 0; i < 3; i++) {
            boolean on = sel == i;
            View row = v(rows[i]);
            row.setBackground(UI.rect(on ? C.FIELD : C.CARD, on ? C.CYAN : C.STROKE, on ? 1.5f : 1, 18));
            if (on) UI.glow(row, UI.alpha(C.CYAN, 0.35f), 10, 18); else UI.noGlow(row);
            UI.tint(v(tiles[i]), OPT_COL[i], 12);
            UI.icon((ImageView) v(icons[i]), OPTS[i][2], OPT_COL[i]);
            ((TextView) v(ts[i])).setText(OPTS[i][0]);
            String sub = OPTS[i][1];
            if (i > 0 && !db.blobConfigured) sub = I18n.t("Not configured on server (Backup__BlobSasUrl)");
            ((TextView) v(ss[i])).setText(sub);
            v(chk[i]).setBackground(on ? UI.grad(0, true, true) : UI.oval(0, C.STROKE, 2));
            v(chkIcon[i]).setVisibility(on ? View.VISIBLE : View.GONE);
        }

        UI.chips((LinearLayout) v(R.id.bc_chips), new String[]{"Daily", "Weekly", "Monthly"}, indexOf(FREQ, sched.frequency, 0), false,
                i -> { sched.frequency = FREQ[i]; save(); });
        String f = sched.frequency;
        ((TextView) v(R.id.bc_runs)).setText(!sched.enabled ? I18n.t("Schedule disabled") :
                "Weekly".equals(f) ? "Runs every Sunday at" : "Monthly".equals(f) ? "Runs on the 1st at" : "Runs every day at");
        ((TextView) v(R.id.bc_time)).setText(String.format(java.util.Locale.US, "%02d:%02d UTC", sched.hour, sched.minute));

        styleBtn(v(R.id.bc_btn), "database", C.CYAN, db.backupRunning ? I18n.t("Backup running…") : I18n.t("Trigger Instant DB Backup"), !db.backupRunning, 16);
    }

    private static Models.Schedule copy(Models.Schedule s, String key) {
        Models.Schedule c = new Models.Schedule();
        c.dbKey = key;
        c.enabled = s == null || s.enabled;
        c.frequency = s == null || s.frequency == null ? "Daily" : s.frequency;
        c.storage = s == null || s.storage == null ? "AzureBlob" : s.storage;
        c.compress = s == null || s.compress;
        c.hour = s == null ? 2 : s.hour;
        c.minute = s == null ? 0 : s.minute;
        c.retentionDays = s == null || s.retentionDays == 0 ? 30 : s.retentionDays;
        return c;
    }

    private static int indexOf(String[] a, String v, int def) {
        for (int i = 0; i < a.length; i++) if (a[i].equals(v)) return i;
        return def;
    }

    private void pickTime() {
        if (sched == null) return;
        new TimePickerDialog(requireContext(), (tp, h, m) -> { sched.hour = h; sched.minute = m; save(); },
                sched.hour, sched.minute, true).show();
    }

    /** Lưu lịch lên server; chỉ Admin. Vẽ lại ngay cho mượt, lỗi thì tải lại bản trên server. */
    private void save() {
        final Models.DbInfo db = db();
        if (db == null || sched == null) return;
        if (!Session.isAdmin()) {
            Store.say(I18n.t("Chỉ Admin được đổi cấu hình backup"));
            sched = null;
            refresh();
            return;
        }
        refresh();
        Net.call(this, ApiClient.get().saveSchedule(db.key, sched), (Models.Schedule s) -> {
            if (s != null) { db.schedule = s; Store.say(I18n.t("Saved · next run ") + Fmt.day(s.nextRunAt)); }
        }, (code, msg) -> { Store.say(msg); sched = null; reloadDbs(); });
    }

    private void instant() {
        final Models.DbInfo db = db();
        if (db == null || busy || db.backupRunning || sched == null) return;
        if (!Session.canOperate()) { Store.say(I18n.t("Vai trò Viewer không được backup")); return; }
        busy = true;
        styleBtn(v(R.id.bc_btn), "check", C.GREEN, I18n.t("Backup started…"), false, 16);
        Net.call(this, ApiClient.get().triggerBackup(db.key, new Models.TriggerRequest(sched.compress, sched.storage)), (Models.TriggerResp r) -> {
            busy = false;
            Store.say(r != null && r.message != null ? r.message : I18n.t("Backup started"));
            reloadDbs();
        }, (code, msg) -> { busy = false; Store.say(msg); reloadDbs(); });
    }
}
