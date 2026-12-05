package com.example.netops;

import android.view.View;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.AuthModels;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

/** Chi tiet 1 container: GET api/Containers/{server}/{name} (docker inspect + so do moi nhat). arg = "serverId/name". */
public class ContainerDetailFragment extends BaseFragment {
    private int serverId = 1;
    private String name = "";
    private Models.ContainerDetail d;

    @Override protected int layout() { return R.layout.fragment_container; }

    /** "2/postgres" -> {2, "postgres"} */
    static Object[] parseArg(String a) {
        if (a == null || !a.contains("/")) return new Object[]{1, a == null ? "" : a};
        int i = a.indexOf('/');
        int sid;
        try { sid = Integer.parseInt(a.substring(0, i)); } catch (NumberFormatException e) { sid = 1; }
        return new Object[]{sid, a.substring(i + 1)};
    }

    @Override protected void init() {
        Object[] p = parseArg(arg());
        serverId = (Integer) p[0];
        name = (String) p[1];
        Models.ContainerItem cached = Store.findContainer(serverId, name);
        ((TextView) v(R.id.hdr_title)).setText(Data.prettyName(name, cached != null ? cached.image : null));
        ((TextView) v(R.id.hdr_sub)).setText(name + " · " + (cached != null ? cached.serverName : "Server " + serverId));
        tap(R.id.cd_copy, () -> { if (d != null && d.imageId != null) { UI.copy(requireContext(), d.imageId); Store.say(I18n.t("Digest copied")); } });
        tap(R.id.cd_ssh, () -> nav().go("terminal", serverId + "/" + name));
        tap(R.id.cd_policy, this::toggleHeal);
        load();
        listen("container", x -> load());
        listen("healing", x -> load());
        every(Store.pollMs() * 2, this::load);
    }

    private void load() {
        Net.call(this, ApiClient.get().container(serverId, name), (Models.ContainerDetail r) -> {
            if (r == null) return;
            d = r;
            render();
        }, (code, msg) -> {
            Store.say(code == 404 ? I18n.t("Container không còn tồn tại") : msg);
            if (code == 404) nav().back();
        });
    }

    private void render() {
        Object[] st = ContainerUi.statusOf(d.status, d.health, d.cpu, d.mem);
        int col = (Integer) st[1];
        boolean up = (Boolean) st[2];
        TextView chip = v(R.id.cd_status);
        chip.setText((String) st[0]);
        chip.setTextColor(col);
        chip.setBackground(UI.rect(UI.alpha(col, 0.14f), 0, 0, 99));
        ((TextView) v(R.id.hdr_title)).setText(Data.prettyName(d.name, d.image));
        ((TextView) v(R.id.hdr_sub)).setText(d.name + " · " + d.serverName);

        int cpu = up ? (int) Math.round(d.cpu) : 0, ram = up ? (int) Math.round(d.mem) : 0;
        ((RingView) v(R.id.cd_cpu_ring)).setProgress(Math.min(1f, cpu / 100f));
        ((RingView) v(R.id.cd_ram_ring)).setProgress(Math.min(1f, ram / 100f));
        ((TextView) v(R.id.cd_cpu_pct)).setText(cpu + "%");
        ((TextView) v(R.id.cd_ram_pct)).setText(ram + "%");
        ((TextView) v(R.id.cd_cpu_sub)).setText(up ? I18n.t("of 1 vCPU core") : "—");
        ((TextView) v(R.id.cd_ram_sub)).setText(up && d.memUsage != null && !d.memUsage.isEmpty() ? d.memUsage.replace(" / ", " / ") : "—");

        ((TextView) v(R.id.cd_up)).setText(up ? Fmt.uptime(d.startedAt)
                : "exited" + (d.exitCode != null ? " (" + d.exitCode + ")" : ""));
        ((TextView) v(R.id.cd_image)).setText(d.image != null ? d.image : "—");
        String digest = d.imageId == null ? "—" : d.imageId.length() > 19 ? d.imageId.substring(0, 13) + "…" + d.imageId.substring(d.imageId.length() - 4) : d.imageId;
        ((TextView) v(R.id.cd_digest)).setText(digest);
        ((TextView) v(R.id.cd_policy)).setText((d.restartPolicy == null ? "no" : d.restartPolicy)
                + " · auto-heal " + (d.autoHeal ? "ON" : "OFF") + (d.healCount > 0 ? " (" + d.healCount + ")" : ""));

        LinearLayout ports = v(R.id.cd_ports);
        ports.removeAllViews();
        if (d.ports != null) for (String p : d.ports) {
            TextView t = new TextView(requireContext());
            t.setText(p);
            t.setTextSize(11);
            t.setTextColor(C.CYAN);
            t.setTypeface(android.graphics.Typeface.MONOSPACE);
            t.setIncludeFontPadding(false);
            t.setPadding(UI.dp(8), UI.dp(3), UI.dp(8), UI.dp(3));
            t.setBackground(UI.rect(UI.alpha(C.CYAN, 0.12f), 0, 0, 8));
            ports.addView(t);
        }

        boolean can = Session.canOperate() && !d.isProtected;
        View restart = v(R.id.cd_restart), stop = v(R.id.cd_stop), start = v(R.id.cd_start);
        restart.setVisibility(up ? View.VISIBLE : View.GONE);
        stop.setVisibility(up ? View.VISIBLE : View.GONE);
        start.setVisibility(up ? View.GONE : View.VISIBLE);
        String title = Data.prettyName(d.name, d.image), detail = d.name + " · " + d.image;
        ContainerUi.tintButton(restart, C.AMBER, can, () -> ConfirmDialog.show(act(), title, d.serverName, detail, "restart",
                () -> ContainerUi.act(this, serverId, name, "restart", this::load)));
        ContainerUi.tintButton(stop, C.RED, can, () -> ConfirmDialog.show(act(), title, d.serverName, detail, "stop",
                () -> ContainerUi.act(this, serverId, name, "stop", this::load)));
        ContainerUi.tintButton(start, C.GREEN, can, () -> ContainerUi.act(this, serverId, name, "start", this::load));

        // Xóa container: chỉ Admin, không áp dụng cho container hệ thống (được bảo vệ)
        TextView del = v(R.id.cd_delete), note = v(R.id.cd_delete_note);
        del.setVisibility(View.VISIBLE);
        note.setVisibility(View.VISIBLE);
        boolean canDel = Session.isAdmin() && !d.isProtected;
        del.setAlpha(canDel ? 1f : 0.4f);
        del.setBackground(UI.rect(UI.alpha(C.RED, 0.08f), UI.alpha(C.RED, 0.35f), 1, 14));
        note.setText(d.isProtected
                ? (I18n.isEn() ? "System container of NetOps – cannot be deleted" : "Container hệ thống của NetOps – không thể xóa")
                : !Session.isAdmin()
                ? (I18n.isEn() ? "Only Admins can delete containers" : "Chỉ Admin được xóa container")
                : (I18n.isEn() ? "Removes the container. Data in volumes is kept." : "Xóa hẳn container. Dữ liệu trong volume vẫn được giữ."));
        del.setOnClickListener(x -> {
            if (!canDel) { Store.say(note.getText().toString()); return; }
            ConfirmDialog.generic(act(),
                    (I18n.isEn() ? "Delete " : "Xóa ") + d.name + "?",
                    I18n.isEn() ? "The container is stopped and removed from " + d.serverName + ". NetOps will not reinstall it."
                            : "Container sẽ bị dừng và xóa khỏi " + d.serverName + ". NetOps sẽ không tự cài lại nó.",
                    d.name + " · " + d.image, "trash", this::remove);
        });
    }

    private void remove() {
        Store.say((I18n.isEn() ? "Deleting " : "Đang xóa ") + name + "…");
        Net.call(this, ApiClient.get().removeContainer(serverId, name), (AuthModels.Msg m) -> {
            Store.say(m != null && m.message != null ? m.message : "Deleted");
            nav().replace("containers");
        });
    }

    /** Bam vao dong "Restart policy" de bat/tat auto-healing cho container nay. */
    private void toggleHeal() {
        if (d == null) return;
        if (!Session.canOperate()) { Store.say(I18n.t("Vai trò Viewer chỉ được xem")); return; }
        final boolean next = !d.autoHeal;
        Net.call(this, ApiClient.get().setPolicy(serverId, name, new Models.PolicyRequest(next)), (AuthModels.Msg m) -> {
            Store.say(m != null && m.message != null ? m.message : (next ? "Auto-heal ON" : "Auto-heal OFF"));
            load();
        });
    }
}
