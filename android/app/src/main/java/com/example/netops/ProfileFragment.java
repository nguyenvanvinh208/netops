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
        tap(R.id.pf_link_pw, this::openPassword);
        tap(R.id.pf_link_infra, () -> nav().go("infra"));
        // Viewer không xem được hạ tầng (API chỉ cho Admin / Operator)
        v(R.id.pf_link_infra).setVisibility(Session.canOperate() ? View.VISIBLE : View.GONE);
        v(R.id.pf_link_infra_div).setVisibility(Session.canOperate() ? View.VISIBLE : View.GONE);
        roleRows();
        themeRow();
        langRow();
        tap(R.id.pf_logout, () -> { Session.logout(); nav().replace("login"); });
        if (Session.profile != null) bind(Session.profile);
        Net.call(this, ApiClient.get().me(), (Models.Profile p) -> { if (p != null) { Session.profile = p; bind(p); roleRows(); } });
        Net.call(this, ApiClient.get().devices(), (List<Models.Device> list) -> devices(list));
    }

    /** SSH Keys chỉ dành cho Admin (quyền tối thiểu): ẩn dòng menu và chip quyền với Operator / Viewer. */
    private void roleRows() {
        int vis = Session.isAdmin() ? View.VISIBLE : View.GONE;
        v(R.id.pf_link_ssh).setVisibility(vis);
        v(R.id.pf_link_ssh_div).setVisibility(vis);
        v(R.id.pf_perm_ssh).setVisibility(vis);
    }

    /** Công tắc sáng / tối. Đổi xong AppCompat dựng lại màn hình với bảng màu mới (vẫn ở trang Hồ sơ). */
    private void themeRow() {
        NetToggle t = v(R.id.pf_dark);
        t.setChecked(Store.darkMode);
        ((TextView) v(R.id.pf_theme_sub)).setText(Store.darkMode ? I18n.t("Đang dùng giao diện tối") : I18n.t("Đang dùng giao diện sáng"));
        t.setOnChange(dark -> {
            Store.darkMode = dark;
            SettingsFragment.saveToServer(this);                  // ghi kèm cài đặt tài khoản (không bắt buộc)
            t.postDelayed(() -> Theme.set(requireContext().getApplicationContext(), dark), 180);   // đợi nút trượt xong
        });
        tap(R.id.pf_theme, () -> t.performClick());
    }

    /** Ngôn ngữ: Tiếng Việt (mặc định) / English. Đổi xong dựng lại màn hình, vẫn ở trang Hồ sơ. */
    private void langRow() {
        final LinearLayout row = v(R.id.pf_lang_chips);
        UI.chips(row, new String[]{"Tiếng Việt", "English"}, I18n.isEn() ? 1 : 0, false, i -> {
            String want = i == 1 ? I18n.EN : I18n.VI;
            if (want.equals(I18n.lang())) return;
            I18n.set(requireContext().getApplicationContext(), want);
            act().recreate();
        });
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
            ((TextView) v(R.id.pf_dev0_sub)).setText(I18n.t("This device · signed in ") + Fmt.date(me.createdAt));
        }
        Models.Device other = null;
        int others = 0;
        for (Models.Device d : list) if (d != me) { if (other == null) other = d; others++; }
        boolean show = other != null;
        v(R.id.pf_dev_div).setVisibility(show ? View.VISIBLE : View.GONE);
        v(R.id.pf_dev1).setVisibility(show ? View.VISIBLE : View.GONE);
        if (show) {
            ((TextView) v(R.id.pf_dev1_name)).setText(other.deviceName + (others > 1 ? "  +" + (others - 1) + " more" : ""));
            ((TextView) v(R.id.pf_dev1_sub)).setText(I18n.t("Last seen ") + Fmt.ago(other.lastUsedAt) + I18n.t(" ago · tap to sign out"));
            final Models.Device target = other;
            v(R.id.pf_dev1).setOnClickListener(x -> ConfirmDialog.generic(act(), I18n.t("Sign out ") + target.deviceName + "?",
                    I18n.t("That device will need to log in again."), I18n.t("Last seen ") + Fmt.ago(target.lastUsedAt) + I18n.t(" ago"), "logout",
                    () -> Net.call(this, ApiClient.get().revokeDevice(target.id), (com.example.netops.net.AuthModels.Msg m) -> {
                        Store.say(m != null && m.message != null ? m.message : I18n.t("Signed out"));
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

    // ---------------------------------------------------------------- đổi mật khẩu
    /** Bảng đổi mật khẩu: mật khẩu hiện tại + mới + nhập lại. Đặt sát phía trên để bàn phím không che. */
    private void openPassword() {
        final android.widget.FrameLayout host = act().overlayHost();
        final android.widget.FrameLayout dim = new android.widget.FrameLayout(act());
        dim.setBackgroundColor(UI.alpha(C.BG, 0.8f));
        final LinearLayout box = new LinearLayout(act());
        box.setOrientation(LinearLayout.VERTICAL);
        box.setClickable(true);
        box.setPadding(UI.dp(20), UI.dp(20), UI.dp(20), UI.dp(20));
        box.setBackground(UI.rect(C.CARD, C.STROKE, 1, 22));
        box.addView(label(I18n.t("Change password"), 18, C.TEXT));
        box.addView(label(I18n.t("At least 8 characters with letters and digits"), 12, C.MUTED));
        final android.widget.EditText cur = pwField(box, I18n.t("Current password"));
        final android.widget.EditText nw = pwField(box, I18n.t("New password"));
        final android.widget.EditText again = pwField(box, I18n.t("Repeat new password"));
        final TextView err = label("", 12.5f, C.RED);
        err.setVisibility(View.GONE);
        box.addView(err);

        LinearLayout btns = new LinearLayout(act());
        btns.setGravity(android.view.Gravity.END);
        btns.setPadding(0, UI.dp(16), 0, 0);
        final TextView cancel = button(I18n.t("Cancel"), C.MUTED);
        final TextView ok = button(I18n.t("Change password"), C.CYAN);
        btns.addView(cancel);
        btns.addView(ok);
        box.addView(btns);

        android.widget.FrameLayout.LayoutParams lp = new android.widget.FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, android.view.Gravity.TOP);
        lp.setMargins(UI.dp(16), UI.dp(90), UI.dp(16), 0);
        dim.addView(box, lp);
        final Runnable close = () -> {
            hideKeyboard(cur);
            if (dim.getParent() != null) host.removeView(dim);
        };
        dim.setOnClickListener(x -> close.run());
        cancel.setOnClickListener(x -> close.run());
        ok.setOnClickListener(x -> {
            String a = cur.getText().toString(), b = nw.getText().toString(), c = again.getText().toString();
            String problem = a.isEmpty() || b.isEmpty() || c.isEmpty() ? I18n.t("Fill in all three fields")
                    : b.length() < 8 || !b.matches(".*[A-Za-z].*") || !b.matches(".*\\d.*") ? I18n.t("At least 8 characters with letters and digits")
                    : !b.equals(c) ? I18n.t("The two new passwords don't match")
                    : b.equals(a) ? I18n.t("New password must differ from the current one") : null;
            if (problem != null) { err.setText(problem); err.setVisibility(View.VISIBLE); return; }
            ok.setEnabled(false);
            java.util.Map<String, String> body = new java.util.HashMap<>();
            body.put("oldPassword", a);
            body.put("newPassword", b);
            Net.call(this, ApiClient.get().changePassword(body), (com.example.netops.net.AuthModels.Msg m) -> {
                close.run();
                Store.say(m != null && m.message != null ? m.message : I18n.t("Password changed"));
            }, (code, msg) -> {                                // vd "Mật khẩu cũ không chính xác."
                ok.setEnabled(true);
                err.setText(msg);
                err.setVisibility(View.VISIBLE);
            });
        });
        host.addView(dim, new android.widget.FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        cur.requestFocus();
        android.view.inputmethod.InputMethodManager im = (android.view.inputmethod.InputMethodManager) act().getSystemService(android.content.Context.INPUT_METHOD_SERVICE);
        cur.postDelayed(() -> im.showSoftInput(cur, 0), 150);
    }

    private TextView label(String s, float sp, int color) {
        TextView t = new TextView(act());
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(color);
        t.setPadding(0, UI.dp(2), 0, UI.dp(2));
        return t;
    }

    private android.widget.EditText pwField(LinearLayout parent, String hint) {
        android.widget.EditText e = new android.widget.EditText(act());
        e.setHint(hint);
        e.setHintTextColor(C.DIM);
        e.setTextColor(C.TEXT);
        e.setTextSize(15);
        e.setSingleLine(true);
        e.setInputType(android.text.InputType.TYPE_CLASS_TEXT | android.text.InputType.TYPE_TEXT_VARIATION_PASSWORD);
        e.setPadding(UI.dp(14), UI.dp(12), UI.dp(14), UI.dp(12));
        e.setBackground(UI.rect(C.FIELD, C.STROKE, 1, 12));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.topMargin = UI.dp(10);
        parent.addView(e, lp);
        return e;
    }

    private TextView button(String label, int color) {
        TextView b = label(label, 14, color);
        b.setPadding(UI.dp(16), UI.dp(10), UI.dp(16), UI.dp(10));
        b.setBackground(UI.rect(UI.alpha(color, 0.14f), UI.alpha(color, 0.45f), 1, 12));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.leftMargin = UI.dp(8);
        b.setLayoutParams(lp);
        return b;
    }

    private void hideKeyboard(View v) {
        android.view.inputmethod.InputMethodManager im = (android.view.inputmethod.InputMethodManager) act().getSystemService(android.content.Context.INPUT_METHOD_SERVICE);
        if (im != null) im.hideSoftInputFromWindow(v.getWindowToken(), 0);
    }

    private void saveAvatar() {
        Net.call(this, ApiClient.get().updateProfile(new Models.ProfileUpdate(null, Store.avatar)), (Models.ProfileResp r) -> {
            if (r != null && r.profile != null) { Session.profile = r.profile; Store.say(I18n.t("Avatar saved")); }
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
