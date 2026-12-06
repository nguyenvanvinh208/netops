package com.example.netops;

import android.view.View;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.AuthModels;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

/**
 * SSH Key Manager (GET api/SshKeys). Hien key dang hoat dong gan nhat (key do Admin cap qua Web Admin / API),
 * neu chua co thi hien key he thong NetOps dung de giam sat (key nay chi xem, khong thu hoi tu app).
 */
public class SshKeysFragment extends BaseFragment {
    private Models.SshKeysResp data;
    private Models.SshKey active;      // key người dùng đang active (null = đang hiện key hệ thống)

    @Override protected int layout() { return R.layout.fragment_sshkeys; }

    @Override protected void init() {
        tap(R.id.ssh_copy, () -> {
            String fp = active != null ? active.fingerprint : data != null && data.systemKey != null ? data.systemKey.fingerprint : null;
            if (fp != null) { UI.copy(requireContext(), fp); Store.say(I18n.t("Fingerprint copied")); }
        });
        tap(R.id.ssh_revoke, this::revoke);
        load();
    }

    private void load() {
        Net.call(this, ApiClient.get().sshKeys(), (Models.SshKeysResp r) -> {
            if (r == null) return;
            data = r;
            active = null;
            if (r.keys != null) for (Models.SshKey k : r.keys) if ("Active".equals(k.status)) { active = k; break; }
            render();
        });
    }

    private void chip(TextView t, String text, int color, boolean dotPrefix) {
        t.setText(dotPrefix ? "● " + text : text);
        t.setTextColor(color);
        t.setBackground(UI.rect(UI.alpha(color, 0.14f), 0, 0, 99));
    }

    private void render() {
        Models.SystemKey sys = data.systemKey;
        boolean user = active != null;
        int keysActive = 0;
        if (data.keys != null) for (Models.SshKey k : data.keys) if ("Active".equals(k.status)) keysActive++;

        chip((TextView) v(R.id.ssh_hdr_chip), (keysActive + 1) + " ACTIVE", C.GREEN, true);
        ((TextView) v(R.id.ssh_key_name)).setText(user ? active.name : "NETOPS-MONITOR (SYSTEM)");
        String type = user ? active.keyType : sys != null ? sys.keyType : "";
        ((TextView) v(R.id.ssh_key_sub)).setText(type.replace("ssh-", "").toUpperCase() + " · "
                + (user ? "added " + Fmt.date(active.createdAt) + (active.createdBy != null ? " by " + active.createdBy : "") : I18n.t("used by NetOps backend")));
        chip((TextView) v(R.id.ssh_key_chip), "CONNECTED", C.GREEN, false);
        String fp = user ? active.fingerprint : sys != null ? sys.fingerprint : "—";
        ((TextView) v(R.id.ssh_fp)).setText(fp.length() > 22 ? fp.substring(0, 16) + "…" + fp.substring(fp.length() - 4) : fp);

        String lastCheck = null;
        if (sys != null && sys.servers != null) for (Models.KeyServer s : sys.servers) if (s.lastCheck != null) lastCheck = s.lastCheck;
        String ago = lastCheck == null ? null : Fmt.ago(lastCheck);
        ((TextView) v(R.id.ssh_last)).setText(user || ago == null ? "—" : "now".equals(ago) ? I18n.t("just now") : ago + I18n.t(" ago"));
        ((TextView) v(R.id.ssh_exp)).setText(user && active.expiresAt != null ? Fmt.date(active.expiresAt) : I18n.t("Never expires"));

        // 3 server: quyền truy cập thật = SSH được (đo bởi MonitorWorker). Hàng thứ 3 ẩn nếu chỉ có 2 server.
        int[] names = {R.id.ssh_srv0_name, R.id.ssh_srv1_name, R.id.ssh_srv2_name}, hosts = {R.id.ssh_srv0_host, R.id.ssh_srv1_host, R.id.ssh_srv2_host};
        int[] chips = {R.id.ssh_srv0_chip, R.id.ssh_srv1_chip, R.id.ssh_srv2_chip};
        int count = sys != null && sys.servers != null ? sys.servers.size() : 2;
        v(R.id.ssh_srv2_row).setVisibility(count >= 3 ? View.VISIBLE : View.GONE);
        v(R.id.ssh_srv2_div).setVisibility(count >= 3 ? View.VISIBLE : View.GONE);
        for (int i = 0; i < 3; i++) {
            Models.KeyServer s = sys != null && sys.servers != null && i < sys.servers.size() ? sys.servers.get(i) : null;
            boolean granted = s != null && "GRANTED".equals(s.access);
            if (user) {
                granted = false;
                if (active.servers != null) for (Models.KeyServer ks : active.servers) if (s != null && ks.id == s.id) granted = true;
            }
            ((TextView) v(names[i])).setText(s != null ? s.name : "Server " + (i + 1));
            ((TextView) v(hosts[i])).setText(s != null ? (s.user != null ? s.user + "@" : "") + s.host : "—");
            chip((TextView) v(chips[i]), granted ? "GRANTED" : user ? "NOT GRANTED" : "NO ACCESS", granted ? C.GREEN : C.RED, false);
        }

        ((TextView) v(R.id.ssh_note)).setText(user
                ? I18n.t("Keys are uploaded on Web Admin (POST api/SshKeys). Revoking removes the key from ~/.ssh/authorized_keys on every server.")
                : I18n.t("No user key uploaded yet. The system key is used by NetOps to monitor servers and cannot be revoked from the app."));
        boolean canRevoke = user && Session.isAdmin();
        DbBaseFragment.styleBtn(v(R.id.ssh_revoke), "trash", canRevoke ? C.RED : C.DIM,
                user ? I18n.t("Revoke ") + active.name : I18n.t("Revoke Active Key"), false, 16);
    }

    private void revoke() {
        if (active == null) { Store.say(I18n.t("Key hệ thống không thể thu hồi từ app")); return; }
        if (!Session.isAdmin()) { Store.say(I18n.t("Chỉ Admin được thu hồi key")); return; }
        final Models.SshKey k = active;
        ConfirmDialog.generic(act(), I18n.t("Revoke ") + k.name + "?",
                I18n.t("This key will be removed from ~/.ssh/authorized_keys on all servers. Anyone using it loses SSH access immediately."),
                k.fingerprint, "trash",
                () -> Net.call(this, ApiClient.get().revokeKey(k.id), (AuthModels.Msg m) -> {
                    Store.say(m != null && m.message != null ? m.message : I18n.t("Key revoked"));
                    load();
                }));
    }
}
