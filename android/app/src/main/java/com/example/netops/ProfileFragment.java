package com.example.netops;

import android.os.Build;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

import java.util.List;

/** Ho so that (GET api/Profile/me): ten, email, vai tro RBAC, avatar (luu len server), thiet bi dang dang nhap. */
public class ProfileFragment extends BaseFragment {
    private static final String[] NAMES = {"Classic", "Shield", "Server", "Bolt"};

    @Override protected int layout() { return R.layout.fragment_profile; }

    @Override protected void init() {
        UI.avatar((ViewGroup) v(R.id.pf_avatar), Store.avatar, false);
        tap(R.id.pf_avatar_box, this::openSheet);
        tap(R.id.pf_link_ssh, () -> nav().go("sshkeys"));
        tap(R.id.pf_link_set, () -> nav().go("settings"));
        tap(R.id.pf_link_infra, () -> nav().go("infra"));
        // Viewer không xem được hạ tầng (API chỉ cho Admin / Operator)
        v(R.id.pf_link_infra).setVisibility(Session.canOperate() ? View.VISIBLE : View.GONE);
        v(R.id.pf_link_infra_div).setVisibility(Session.canOperate() ? View.VISIBLE : View.GONE);
        themeRow();
        tap(R.id.pf_logout, () -> { Session.logout(); nav().replace("login"); });
        if (Session.profile != null) bind(Session.profile);
        Net.call(this, ApiClient.get().me(), (Models.Profile p) -> { if (p != null) { Session.profile = p; bind(p); } });
        Net.call(this, ApiClient.get().devices(), (List<Models.Device> list) -> devices(list));
    }

    /** Công tắc sáng / tối. Đổi xong AppCompat dựng lại màn hình với bảng màu mới (vẫn ở trang Hồ sơ). */
    private void themeRow() {
        NetToggle t = v(R.id.pf_dark);
        t.setChecked(Store.darkMode);
        ((TextView) v(R.id.pf_theme_sub)).setText(Store.darkMode ? "Đang dùng giao diện tối" : "Đang dùng giao diện sáng");
        t.setOnChange(dark -> {
            Store.darkMode = dark;
            SettingsFragment.saveToServer(this);                  // ghi kèm cài đặt tài khoản (không bắt buộc)
            t.postDelayed(() -> Theme.set(requireContext().getApplicationContext(), dark), 180);   // đợi nút trượt xong
        });
        tap(R.id.pf_theme, () -> t.performClick());
    }

    private void bind(Models.Profile p) {
        Store.avatar = Math.max(0, Math.min(3, p.avatar));
        UI.avatar((ViewGroup) v(R.id.pf_avatar), Store.avatar, false);
        // chữ cái đầu trong avatar Classic
        TextView letter = (TextView) ((ViewGroup) v(R.id.pf_avatar)).getChildAt(0);
        String name = p.displayName != null && !p.displayName.isEmpty() ? p.displayName : p.email;
        letter.setText(name.substring(0, 1).toUpperCase());
        ((TextView) v(R.id.pf_name)).setText(name);
        ((TextView) v(R.id.pf_email)).setText(p.email);
        String role = p.role == null ? "Operator" : p.role;
        int rc = "Admin".equals(role) ? C.CYAN : "Operator".equals(role) ? C.VIOLET : C.MUTED;
        UI.pill((TextView) v(R.id.pf_role), "Admin".equals(role) ? "SUPER ADMIN" : role.toUpperCase(), rc);
        String rbac = "Admin".equals(role) ? "RBAC: FULL ACCESS" : "Operator".equals(role) ? "RBAC: OPERATE" : "RBAC: READ-ONLY";
        UI.pill((TextView) v(R.id.pf_rbac), rbac, "Viewer".equals(role) ? C.AMBER : C.GREEN);
        ((TextView) v(R.id.hdr_sub)).setText(role + " account");
        if (p.settings != null) SettingsFragment.applyFrom(p.settings);
    }

    private void devices(List<Models.Device> list) {
        if (list == null) return;
        // phiên mới dùng gần nhất trên máy này ~ "This device"
        String model = Build.MODEL;
        Models.Device me = null;
        for (Models.Device d : list) if (model.equals(d.deviceName)) { me = d; break; }
        if (me == null && !list.isEmpty()) me = list.get(0);
        if (me != null) {
            ((TextView) v(R.id.pf_dev0_name)).setText(me.deviceName);
            ((TextView) v(R.id.pf_dev0_sub)).setText("This device · signed in " + Fmt.date(me.createdAt));
        }
        Models.Device other = null;
        int others = 0;
        for (Models.Device d : list) if (d != me) { if (other == null) other = d; others++; }
        boolean show = other != null;
        v(R.id.pf_dev_div).setVisibility(show ? View.VISIBLE : View.GONE);
        v(R.id.pf_dev1).setVisibility(show ? View.VISIBLE : View.GONE);
        if (show) {
            ((TextView) v(R.id.pf_dev1_name)).setText(other.deviceName + (others > 1 ? "  +" + (others - 1) + " more" : ""));
            ((TextView) v(R.id.pf_dev1_sub)).setText("Last seen " + Fmt.ago(other.lastUsedAt) + " ago · tap to sign out");
            final Models.Device target = other;
            v(R.id.pf_dev1).setOnClickListener(x -> ConfirmDialog.generic(act(), "Sign out " + target.deviceName + "?",
                    "That device will need to log in again.", "Last seen " + Fmt.ago(target.lastUsedAt) + " ago", "logout",
                    () -> Net.call(this, ApiClient.get().revokeDevice(target.id), (com.example.netops.net.AuthModels.Msg m) -> {
                        Store.say(m != null && m.message != null ? m.message : "Signed out");
                        Net.call(this, ApiClient.get().devices(), (List<Models.Device> l) -> devices(l));
                    })));
        }
    }

    /** Bang chon avatar (lop phu day man hinh). */
    private void openSheet() {
        final FrameLayout host = act().overlayHost();
        final View sheet = LayoutInflater.from(act()).inflate(R.layout.view_avatar_sheet, host, false);
        View card = sheet.findViewById(R.id.sh_card);
        card.setPadding(card.getPaddingLeft(), card.getPaddingTop(), card.getPaddingRight(), UI.dp(34) + act().bottomInset());
        final LinearLayout row = sheet.findViewById(R.id.sh_avatars);
        fillAvatars(row);
        final Runnable close = () -> host.removeView(sheet);
        sheet.setOnClickListener(x -> close.run());
        sheet.findViewById(R.id.sh_done).setOnClickListener(x -> { close.run(); saveAvatar(); });
        host.addView(sheet);
    }

    private void saveAvatar() {
        Net.call(this, ApiClient.get().updateProfile(new Models.ProfileUpdate(null, Store.avatar)), (Models.ProfileResp r) -> {
            if (r != null && r.profile != null) { Session.profile = r.profile; Store.say("Avatar saved"); }
        });
    }

    private void fillAvatars(final LinearLayout row) {
        row.removeAllViews();
        for (int i = 0; i < 4; i++) {
            final int idx = i;
            boolean sel = Store.avatar == i;
            ViewGroup opt = (ViewGroup) UI.inflate(row, R.layout.item_avatar_opt);
            UI.avatar((ViewGroup) opt.getChildAt(0), i, sel);
            TextView name = (TextView) opt.getChildAt(1);
            name.setText(NAMES[i]);
            name.setTextColor(sel ? C.CYAN : C.MUTED);
            opt.setOnClickListener(x -> {
                Store.avatar = idx;
                fillAvatars(row);
                UI.avatar((ViewGroup) v(R.id.pf_avatar), Store.avatar, false);
            });
            row.addView(opt);
        }
    }
}
