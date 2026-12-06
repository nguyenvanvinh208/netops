package com.example.netops;

import android.app.DownloadManager;
import android.content.Context;
import android.net.Uri;
import android.os.Environment;
import android.view.View;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.AuthModels;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

/** Restore Points: cac ban backup that (GET api/Databases/{key}/backups), Restore (chi Admin) va Download. */
public class RestoreFragment extends DbBaseFragment {
    private Models.BackupsResp data;
    private String loadedKey;

    @Override protected int layout() { return R.layout.fragment_restore; }
    @Override protected int tabIndex() { return 1; }
    @Override protected String subtitle(Models.DbInfo db) { return db.name + " · restore points"; }

    @Override protected void onDbChanged() { data = null; loadBackups(); }

    @Override protected void bind(Models.DbInfo db) {
        if (!db.key.equals(loadedKey)) { loadedKey = db.key; data = null; loadBackups(); }
        renderList(db);
    }

    @Override protected void reloadDbs() {
        super.reloadDbs();
        loadBackups();
    }

    private void loadBackups() {
        final Models.DbInfo db = db();
        if (db == null) return;
        Net.call(this, ApiClient.get().backups(db.key, 30), (Models.BackupsResp r) -> {
            Models.DbInfo cur = db();
            if (cur == null || !cur.key.equals(db.key)) return;
            data = r;
            renderList(cur);
        });
    }

    private void renderList(Models.DbInfo db) {
        int n = data == null ? 0 : data.count;
        ((RingView) v(R.id.rs_ring)).setProgress(Math.min(1f, n / 30f));
        ((TextView) v(R.id.rs_num)).setText(data == null ? "–" : String.valueOf(n));
        ((TextView) v(R.id.rs_sub)).setText(data == null ? "loading…"
                : (I18n.isEn() ? "Latest " : "Mới nhất ") + (data.latestAt == null ? (I18n.isEn() ? "never" : "chưa có")
                        : "now".equals(Fmt.ago(data.latestAt)) ? I18n.t("vừa xong") : Fmt.ago(data.latestAt) + I18n.t(" trước"))
                        + (I18n.isEn() ? " · Total " : " · Tổng ") + data.totalSize);

        if (db.restore != null && "Running".equals(db.restore.status))
            ((TextView) v(R.id.rs_sub)).setText(I18n.t("Restoring backup #") + db.restore.backupId + "…");

        LinearLayout list = v(R.id.rs_list);
        list.removeAllViews();
        if (data == null || data.items == null) return;
        for (final Models.BackupDto s : data.items) {
            boolean ok = "Success".equals(s.status), running = "Running".equals(s.status);
            boolean manual = "Manual".equals(s.kind);
            int tile = !ok && !running ? C.RED : manual ? C.VIOLET : C.CYAN;
            View it = UI.inflate(list, R.layout.item_snapshot);
            UI.tint(it.findViewById(R.id.sn_tile), tile, 13);
            UI.icon((ImageView) it.findViewById(R.id.sn_icon), "archive", tile);
            ((TextView) it.findViewById(R.id.sn_title)).setText(Fmt.day(s.startedAt));
            String tool = "sqlserver".equals(db.engine) ? ".bak" : "pg_dump";
            String src = running ? "running…" : ok ? tool + (s.compressed ? " · compressed · " : " · ") + storageName(s.storage)
                    : "FAILED · " + (s.message == null ? "" : s.message);
            ((TextView) it.findViewById(R.id.sn_src)).setText(src);
            ((TextView) it.findViewById(R.id.sn_size)).setText(ok ? s.size : "—");
            UI.pill((TextView) it.findViewById(R.id.sn_kind), running ? "RUNNING" : !ok ? "FAILED" : manual ? "MANUAL" : "AUTO", tile);

            View restore = it.findViewById(R.id.sn_restore), download = it.findViewById(R.id.sn_download);
            boolean canRestore = ok && Session.isAdmin();
            styleBtn(restore, "restore", canRestore ? C.CYAN : C.DIM, "Restore", false, 12);
            styleBtn(download, "download", ok && Session.canOperate() ? C.TEXT : C.DIM, I18n.t("Download"), false, 12);
            restore.setOnClickListener(x -> {
                if (!ok) return;
                if (!Session.isAdmin()) { Store.say(I18n.t("Chỉ Admin được khôi phục database")); return; }
                confirmRestore(db, s);
            });
            download.setOnClickListener(x -> { if (ok) download(s); });
            list.addView(it);
        }
    }

    private void confirmRestore(final Models.DbInfo db, final Models.BackupDto s) {
        ConfirmDialog.generic(act(), "Restore " + db.name + "?",
                "The database \"" + db.database + "\" will be replaced with the backup from " + Fmt.day(s.startedAt)
                        + I18n.t(". Data written after that time will be lost."),
                s.fileName + " · " + s.size, "restore",
                () -> Net.call(this, ApiClient.get().restore(s.id), (AuthModels.Msg m) -> {
                    Store.say(m != null && m.message != null ? m.message : I18n.t("Restore started"));
                    reloadDbs();
                }));
    }

    /** Tải file backup về thư mục Download của máy (DownloadManager, kèm JWT). */
    private void download(final Models.BackupDto s) {
        if (!Session.canOperate()) { Store.say(I18n.t("Vai trò Viewer không được tải backup")); return; }
        // gọi 1 API nhẹ trước để chắc chắn JWT còn hạn (Authenticator tự refresh nếu cần)
        Net.call(this, ApiClient.get().me(), (Models.Profile p) -> {
            DownloadManager.Request req = new DownloadManager.Request(Uri.parse(ApiClient.BASE_URL + "api/Backups/" + s.id + "/download"));
            req.addRequestHeader("Authorization", "Bearer " + Session.token);
            req.setTitle(s.fileName);
            req.setDescription("NetOps backup · " + s.size);
            req.setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED);
            req.setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, s.fileName);
            DownloadManager dm = (DownloadManager) requireContext().getSystemService(Context.DOWNLOAD_SERVICE);
            dm.enqueue(req);
            Store.say(I18n.t("Downloading ") + s.fileName + " → Downloads");
        });
    }
}
