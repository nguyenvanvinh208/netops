package com.example.netops;

import android.graphics.Typeface;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.AuthModels;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * Hạ tầng (GET api/Infra/...): trạng thái máy ảo Azure của từng server, đề xuất chờ duyệt (đổi cỡ, GPU, dựng lại),
 * thao tác (bật / khởi động lại / redeploy / đổi cỡ / dựng lại / cài lại container), tạo & xóa server, lịch sử tự động.
 * Giao diện dựng bằng code để dùng lại màu / bo góc của app (UI, C).
 */
public class InfraFragment extends BaseFragment {
    private LinearLayout list;
    private Models.InfraStatus status;
    private List<Models.InfraServer> servers;
    private List<Models.InfraAction> actions;
    private String error;

    @Override protected int layout() { return R.layout.fragment_infra; }

    @Override protected void init() {
        list = v(R.id.inf_list);
        tap(R.id.inf_refresh, this::load);
        v(R.id.inf_add).setVisibility(Session.isAdmin() ? View.VISIBLE : View.GONE);
        tap(R.id.inf_add, this::openCreate);
        listen("infra", p -> load());              // thao tác đổi trạng thái -> tải lại
        render();
        load();
        every(15_000, this::load);
    }

    private void load() {
        Net.call(this, ApiClient.get().infraStatus(), (Models.InfraStatus s) -> { status = s; render(); }, (c, m) -> { error = m; render(); });
        Net.call(this, ApiClient.get().infraServers(), (List<Models.InfraServer> l) -> { servers = l; error = null; render(); }, (c, m) -> { error = m; render(); });
        Net.call(this, ApiClient.get().infraActions(40), (List<Models.InfraAction> l) -> { actions = l; render(); }, (c, m) -> { });
    }

    // ================================================================== vẽ màn hình
    private void render() {
        list.removeAllViews();
        if (error != null && servers == null) { list.addView(note(error, C.RED)); return; }
        if (servers == null) { list.addView(note(I18n.t("Đang tải…"), C.MUTED)); return; }

        // kết nối Azure
        if (status != null && status.azure != null) {
            Models.InfraAzure az = status.azure;
            if (az.ready) {
                TextView t = text("● Azure · " + az.resourceGroup + " · " + az.location, 12, C.MUTED, false);
                t.setPadding(UI.dp(4), 0, 0, 0);
                list.addView(t);
            } else list.addView(note(I18n.t("Chưa kết nối Azure: ") + az.error, C.AMBER));
        }

        // đề xuất chờ duyệt
        List<Models.InfraAction> waiting = new ArrayList<>();
        if (actions != null) for (Models.InfraAction a : actions) if (a.waiting()) waiting.add(a);
        if (!waiting.isEmpty()) {
            LinearLayout c = card(C.AMBER);
            c.addView(text(I18n.t("Chờ duyệt (") + waiting.size() + ")", 16, C.TEXT, true));
            for (Models.InfraAction a : waiting) {
                c.addView(gap(10));
                c.addView(text(a.title + " · " + a.serverName, 14, C.TEXT, true));
                c.addView(text(a.reason + " · " + Fmt.ago(a.createdAt) + I18n.t(" trước"), 12, C.MUTED, false));
                if (Session.isAdmin()) {
                    ViewGroup row = buttons(c);
                    row.addView(button(I18n.t("Từ chối"), C.MUTED, () -> decide(a, false)));
                    row.addView(button(I18n.t("Duyệt"), C.CYAN, () -> decide(a, true)));
                }
            }
            list.addView(c);
        }

        for (Models.InfraServer s : servers) list.addView(serverCard(s));

        // lịch sử thao tác gần đây
        if (actions != null && !actions.isEmpty()) {
            LinearLayout c = card(C.STROKE);
            c.addView(text(I18n.t("Thao tác gần đây"), 16, C.TEXT, true));
            int n = 0;
            for (Models.InfraAction a : actions) {
                if (a.waiting() || n++ >= 8) continue;
                c.addView(gap(10));
                LinearLayout r = row();
                TextView st = text(statusText(a.status), 11, statusColor(a.status), true);
                UI.pill(st, statusText(a.status), statusColor(a.status));
                st.setPadding(UI.dp(8), UI.dp(3), UI.dp(8), UI.dp(3));
                r.addView(st);
                TextView t = text("  " + a.title + " · " + a.serverName, 13, C.TEXT, false);
                t.setLayoutParams(new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));
                t.setMaxLines(1);
                t.setEllipsize(android.text.TextUtils.TruncateAt.END);
                r.addView(t);
                r.addView(text(Fmt.ago(a.createdAt), 11, C.DIM, false));
                c.addView(r);
                c.addView(text(("auto".equals(a.trigger) ? "Tự động · " : (a.requestedBy + " · ")) + a.reason, 11, C.MUTED, false));
            }
            list.addView(c);
        }
    }

    private View serverCard(final Models.InfraServer s) {
        LinearLayout c = card(s.online ? C.STROKE : C.RED);
        // dòng tên
        LinearLayout head = row();
        View dot = new View(act());
        dot.setBackground(UI.oval(s.online ? C.GREEN : C.RED, 0, 0));
        LinearLayout.LayoutParams dl = new LinearLayout.LayoutParams(UI.dp(10), UI.dp(10));
        dl.rightMargin = UI.dp(10);
        head.addView(dot, dl);
        TextView name = text(s.name, 17, C.TEXT, true);
        name.setLayoutParams(new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));
        head.addView(name);
        if (s.vm != null) head.addView(pill(s.vm.size.replace("Standard_", ""), C.VIOLET));
        c.addView(head);

        String power = s.vm == null ? (s.azureVm == null || s.azureVm.isEmpty() ? I18n.t("chưa gắn máy ảo Azure") : I18n.t("không đọc được máy ảo"))
                : powerText(s.vm.power);
        c.addView(text(roleText(s.role) + " · " + s.host + " · " + power + (s.self ? I18n.t(" · máy chạy API") : "") + (s.managed ? I18n.t(" · NetOps tạo") : ""), 12, C.MUTED, false));
        c.addView(gap(8));
        c.addView(text(s.online
                ? String.format(Locale.US, "CPU %.0f%%  ·  RAM %.0f%%  ·  Disk %.0f%%", s.cpu, s.ram, s.disk)
                        + (s.gpu == null || s.gpu.isEmpty() ? "" : "  ·  GPU: " + s.gpu)
                : I18n.t("Mất kết nối SSH"), 13, s.online ? C.TEXT : C.RED, false));
        c.addView(text(s.specs + I18n.t(" container được bảo vệ"), 12, C.MUTED, false));

        if (s.vmError != null && s.azureVm != null && !s.azureVm.isEmpty()) { c.addView(gap(8)); c.addView(note(s.vmError, C.AMBER)); }
        if (s.missing != null && !s.missing.isEmpty()) { c.addView(gap(8)); c.addView(note(I18n.t("Thiếu container: ") + join(s.missing), C.AMBER)); }
        if (s.needsGpu && (s.gpu == null || s.gpu.isEmpty())) { c.addView(gap(8)); c.addView(note(I18n.t("Có container cần GPU nhưng máy không có GPU."), C.AMBER)); }
        if (s.pending != null) {
            c.addView(gap(8));
            c.addView(note((s.pending.waiting() ? I18n.t("Chờ duyệt: ") : I18n.t("Đang chạy: ")) + s.pending.title
                    + (s.pending.lastLog != null ? "\n" + s.pending.lastLog : ""), C.CYAN));
        }

        // chính sách: 1 dòng tóm tắt, chạm để chỉnh (chỉ chỉnh 1 lần rồi để đó, không cần 4 nút trên màn hình)
        if (s.policy != null && s.azureVm != null && !s.azureVm.isEmpty()) {
            c.addView(gap(10));
            LinearLayout pr = row();
            pr.setPadding(UI.dp(12), UI.dp(10), UI.dp(12), UI.dp(10));
            pr.setBackground(UI.rect(C.FIELD, C.STROKE, 1, 12));
            TextView pt = text(policySummary(s), 12.5f, C.TEXT, false);
            pt.setLayoutParams(new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));
            pr.addView(pt);
            pr.addView(text("  ›", 18, C.MUTED, true));
            pr.setOnClickListener(x -> openPolicy(s));
            c.addView(pr);
        }

        // thao tác: chỉ 2 nút hay dùng + "⋯" chứa thao tác hiếm / nguy hiểm
        c.addView(gap(4));
        ViewGroup row = buttons(c);
        boolean hasVm = s.azureVm != null && !s.azureVm.isEmpty() && s.vm != null;
        boolean busy = s.pending != null;
        if (hasVm && !busy) {
            if (!"running".equals(s.vm.power)) row.addView(button(I18n.isEn() ? "Start VM" : "Bật máy", C.GREEN, () -> act(s, "start", null)));
            else row.addView(button(I18n.t("Khởi động lại"), C.CYAN, () -> act(s, "restart", null)));
            if (Session.isAdmin()) row.addView(button(I18n.t("Đổi cỡ"), C.VIOLET, () -> openResize(s)));
        }
        if (!busy && s.missing != null && !s.missing.isEmpty()) row.addView(button(I18n.t("Cài lại ") + s.missing.size() + " container", C.AMBER, () -> act(s, "reinstall", null)));
        if (!busy && Session.isAdmin() && ((hasVm) || s.managed)) row.addView(button("  ⋯  ", C.MUTED, () -> openMore(s, hasVm)));
        if (row.getChildCount() == 0) row.setVisibility(View.GONE);
        return c;
    }

    // ================================================================== thao tác
    private void act(final Models.InfraServer s, final String kind, final String size) {
        String[] t = confirmText(s, kind, size);
        ConfirmDialog.generic(act(), t[0], t[1], s.name + (s.vm != null ? " · " + s.vm.size : ""), "server", () ->
                Net.call(this, ApiClient.get().infraAct(s.id, new Models.InfraActRequest(kind, size)), (AuthModels.Msg m) -> {
                    Store.say(m != null && m.message != null ? m.message : I18n.t("Đã gửi"));
                    load();
                }));
    }

    private String[] confirmText(Models.InfraServer s, String kind, String size) {
        switch (kind) {
            case "start": return new String[]{"Bật " + s.name + "?", "Máy ảo sẽ được bật trên Azure."};
            case "restart": return new String[]{"Khởi động lại " + s.name + "?", "Mọi container trên máy dừng khoảng 1–3 phút."};
            case "redeploy": return new String[]{"Chuyển " + s.name + " sang host khác?", "Azure chuyển máy sang máy chủ vật lý khác rồi bật lại (5–15 phút). Dùng khi khởi động lại không giúp được."};
            case "resize": return new String[]{"Đổi " + s.name + " sang " + size + "?", "Máy sẽ khởi động lại, gián đoạn vài phút."};
            case "rebuild": return new String[]{"Dựng lại " + s.name + "?", "Xóa máy hỏng, tạo máy mới cùng IP, cài Docker, dựng lại container và khôi phục database từ bản sao lưu mới nhất. Dữ liệu sau lần sao lưu cuối sẽ mất."};
            case "reinstall": return new String[]{"Cài lại container?", "Dựng lại " + join(s.missing) + " theo công thức đã lưu, giữ volume dữ liệu."};
            default: return new String[]{kind, ""};
        }
    }

    private void decide(final Models.InfraAction a, final boolean ok) {
        ConfirmDialog.generic(act(), (ok ? I18n.t("Duyệt: ") : I18n.t("Từ chối: ")) + a.title + "?", a.reason, a.serverName, ok ? "check" : "trash", () ->
                Net.call(this, ok ? ApiClient.get().infraApprove(a.id) : ApiClient.get().infraReject(a.id), (AuthModels.Msg m) -> {
                    Store.say(m != null && m.message != null ? m.message : I18n.t("Xong"));
                    load();
                }));
    }

    private void policy(final Models.InfraServer s, String key, Object value) {
        if (!Session.isAdmin()) { Store.say(I18n.t("Chỉ Admin đổi được chính sách")); return; }
        Map<String, Object> body = new HashMap<>();
        body.put(key, value);
        Net.call(this, ApiClient.get().infraPolicy(s.id, body), (AuthModels.Msg m) -> load());
    }

    private void deleteServer(final Models.InfraServer s) {
        ConfirmDialog.generic(act(), I18n.t("Xóa server ") + s.name + "?", I18n.t("Xóa máy ảo, ổ đĩa và card mạng trên Azure. Không thể hoàn tác."), s.host, "trash", () ->
                Net.call(this, ApiClient.get().infraDelete(s.id), (AuthModels.Msg m) -> {
                    Store.say(m != null && m.message != null ? m.message : I18n.t("Đang xóa"));
                    load();
                }));
    }

    // ---------------------------------------------------------------- chính sách tự sửa
    private String policySummary(Models.InfraServer s) {
        Models.InfraPolicy p = s.policy;
        List<String> on = new ArrayList<>();
        if (!s.self && p.autoRestart) on.add(I18n.t("bật lại máy"));
        if (!s.self && p.autoRebuild) on.add(I18n.t("dựng lại máy"));
        if (p.autoReinstall) on.add(I18n.t("cài lại container"));
        String fix = on.isEmpty() ? I18n.t("Tự sửa: tắt") : I18n.t("Tự sửa: ") + join(on);
        String mode = p.scaleMode == null ? "Suggest" : p.scaleMode;
        String scale = I18n.t("Nâng cấp: ") + (I18n.isEn() ? ("Off".equals(mode) ? "off" : "Auto".equals(mode) ? "automatic" : "suggest") : ("Off".equals(mode) ? "tắt" : "Auto".equals(mode) ? "tự động" : "đề xuất"));
        return (s.self ? I18n.t("Máy chạy API · watchdog Server 3 theo dõi\n") : "") + fix + "\n" + scale;
    }

    private void openPolicy(final Models.InfraServer s) {
        if (!Session.isAdmin()) { Store.say(I18n.t("Chỉ Admin đổi được chính sách")); return; }
        final LinearLayout box = sheet(I18n.t("Tự sửa · ") + s.name, I18n.t("NetOps tự làm những việc được bật khi phát hiện sự cố."));
        final LinearLayout body = new LinearLayout(act());
        body.setOrientation(LinearLayout.VERTICAL);
        box.addView(body);
        final Runnable[] draw = new Runnable[1];
        draw[0] = () -> {
            body.removeAllViews();
            Models.InfraPolicy p = s.policy;
            if (s.self) body.addView(note(I18n.t("Đây là máy chạy NetOps: nếu máy chết thì NetOps không tự cứu được, nên việc bật lại / dựng lại do watchdog trên Server 3 đảm nhận."), C.CYAN));
            else {
                body.addView(policyRow(I18n.t("Tự bật lại máy"), I18n.t("Máy ảo bị tắt trên Azure thì tự bật lên"), p.autoRestart,
                        () -> setPolicy(s, "autoRestart", p.autoRestart = !p.autoRestart, draw[0])));
                body.addView(policyRow(I18n.t("Tự dựng lại máy"), I18n.t("Máy hỏng hẳn thì tạo máy mới cùng IP, khôi phục từ backup"), p.autoRebuild,
                        () -> setPolicy(s, "autoRebuild", p.autoRebuild = !p.autoRebuild, draw[0])));
            }
            body.addView(policyRow(I18n.t("Tự cài lại container"), I18n.t("Container mất hẳn thì tạo lại theo công thức đã lưu"), p.autoReinstall,
                    () -> setPolicy(s, "autoReinstall", p.autoReinstall = !p.autoReinstall, draw[0])));
            body.addView(gap(10));
            body.addView(text(I18n.t("Nâng cấp cỡ máy khi quá tải"), 13, C.TEXT, true));
            body.addView(gap(6));
            final String[] modes = {"Off", "Suggest", "Auto"};
            final String[] names = I18n.isEn() ? new String[]{"Off", "Suggest", "Auto"} : new String[]{"Tắt", "Đề xuất", "Tự động"};
            String cur = p.scaleMode == null ? "Suggest" : p.scaleMode;
            int idx = "Off".equals(cur) ? 0 : "Auto".equals(cur) ? 2 : 1;
            LinearLayout chips = new LinearLayout(act());
            body.addView(chips);
            UI.chips(chips, names, idx, false, i -> { p.scaleMode = modes[i]; setPolicy(s, "scaleMode", modes[i], draw[0]); });
            body.addView(gap(4));
            body.addView(text(I18n.t("Đề xuất: chờ Admin duyệt. Tự động: tự đổi cỡ (tốn thêm phí)."), 11.5f, C.MUTED, false));
        };
        draw[0].run();
    }

    private View policyRow(String title, String sub, boolean on, Runnable onTap) {
        LinearLayout r = row();
        r.setPadding(0, UI.dp(8), 0, UI.dp(8));
        LinearLayout col = new LinearLayout(act());
        col.setOrientation(LinearLayout.VERTICAL);
        col.setLayoutParams(new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));
        col.addView(text(title, 14, C.TEXT, true));
        col.addView(text(sub, 11.5f, C.MUTED, false));
        r.addView(col);
        TextView sw = pill(I18n.isEn() ? (on ? "ON" : "OFF") : (on ? "BẬT" : "TẮT"), on ? C.GREEN : C.MUTED);
        r.addView(sw);
        r.setOnClickListener(x -> onTap.run());
        return r;
    }

    private void setPolicy(final Models.InfraServer s, String key, Object value, Runnable redraw) {
        redraw.run();                                         // đổi ngay trên màn hình, server xác nhận sau
        Map<String, Object> body = new HashMap<>();
        body.put(key, value);
        Net.call(this, ApiClient.get().infraPolicy(s.id, body), (AuthModels.Msg m) -> load(), (c, m) -> { Store.say(m); load(); closeSheet(); });
    }

    // ---------------------------------------------------------------- thao tác khác (hiếm dùng / nguy hiểm)
    private void openMore(final Models.InfraServer s, boolean hasVm) {
        final LinearLayout box = sheet(I18n.t("Thao tác khác · ") + s.name, I18n.t("Chỉ dùng khi Khởi động lại không giải quyết được."));
        if (hasVm) {
            box.addView(moreRow(I18n.t("Redeploy"), I18n.t("Azure chuyển máy sang máy chủ vật lý khác (5–15 phút)"), C.CYAN,
                    () -> { closeSheet(); act(s, "redeploy", null); }));
            if (!s.self) box.addView(moreRow(I18n.t("Dựng lại máy"), I18n.t("Xóa máy hỏng, tạo máy mới, khôi phục từ backup. Mất dữ liệu sau lần backup cuối."), C.RED,
                    () -> { closeSheet(); act(s, "rebuild", null); }));
        }
        if (s.managed) box.addView(moreRow(I18n.t("Xóa server"), I18n.t("Xóa máy ảo, ổ đĩa, card mạng trên Azure. Không thể hoàn tác."), C.RED,
                () -> { closeSheet(); deleteServer(s); }));
    }

    private View moreRow(String title, String sub, int color, Runnable onTap) {
        LinearLayout r = new LinearLayout(act());
        r.setOrientation(LinearLayout.VERTICAL);
        r.setPadding(UI.dp(14), UI.dp(12), UI.dp(14), UI.dp(12));
        r.setBackground(UI.rect(UI.alpha(color, 0.08f), UI.alpha(color, 0.35f), 1, 12));
        r.addView(text(title, 14, color, true));
        r.addView(text(sub, 11.5f, C.MUTED, false));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = UI.dp(8);
        r.setLayoutParams(lp);
        r.setOnClickListener(x -> onTap.run());
        return r;
    }

    // ---------------------------------------------------------------- đổi cỡ
    private void openResize(final Models.InfraServer s) {
        if (status == null || status.sizeLadder == null) { Store.say(I18n.t("Chưa tải được danh sách cỡ máy")); return; }
        final List<String> sizes = new ArrayList<>(status.sizeLadder);
        final int[] sel = {Math.max(0, sizes.indexOf(s.vm.size))};
        final LinearLayout box = sheet(I18n.t("Đổi cỡ ") + s.name, I18n.t("Cỡ hiện tại: ") + s.vm.size);
        final LinearLayout chips = new LinearLayout(act());
        chips.setOrientation(LinearLayout.VERTICAL);
        final Runnable[] draw = new Runnable[1];
        draw[0] = () -> {
            chips.removeAllViews();
            for (int i = 0; i < sizes.size(); i++) {
                final int idx = i;
                boolean on = i == sel[0];
                TextView t = text(sizes.get(i).replace("Standard_", "") + (sizes.get(i).equalsIgnoreCase(s.vm.size) ? "  (hiện tại)" : ""), 14, on ? C.CYAN : C.TEXT, on);
                t.setPadding(UI.dp(14), UI.dp(12), UI.dp(14), UI.dp(12));
                t.setBackground(UI.rect(on ? UI.alpha(C.CYAN, 0.14f) : C.FIELD, on ? UI.alpha(C.CYAN, 0.5f) : C.STROKE, 1, 12));
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                lp.bottomMargin = UI.dp(8);
                t.setOnClickListener(x -> { sel[0] = idx; draw[0].run(); });
                chips.addView(t, lp);
            }
        };
        draw[0].run();
        box.addView(chips);
        box.addView(button(I18n.t("Đổi cỡ"), C.CYAN, () -> {
            String size = sizes.get(sel[0]);
            if (size.equalsIgnoreCase(s.vm.size)) { Store.say("Chọn cỡ khác cỡ hiện tại"); return; }
            closeSheet();
            act(s, "resize", size);
        }));
    }

    // ---------------------------------------------------------------- tạo server
    private void openCreate() {
        if (status == null || status.azure == null || !status.azure.ready) { Store.say(I18n.t("Chưa kết nối Azure")); return; }
        final LinearLayout box = sheet(I18n.t("Tạo server mới"), I18n.t("Ubuntu + Docker, cùng VNet với Server 1, tự đưa vào giám sát (3–8 phút, có tính phí Azure)."));
        final EditText name = new EditText(act());
        name.setHint(I18n.t("tên máy ảo, vd netops-worker1"));
        name.setHintTextColor(C.DIM);
        name.setTextColor(C.TEXT);
        name.setTextSize(15);
        name.setSingleLine(true);
        name.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        name.setPadding(UI.dp(14), UI.dp(12), UI.dp(14), UI.dp(12));
        name.setBackground(UI.rect(C.FIELD, C.STROKE, 1, 12));
        box.addView(name);
        box.addView(gap(12));

        final String[] roles = {"Docker", "Web", "Database"};
        final String[] roleNames = {I18n.t("Docker trống"), "Web (Nginx)", "Database (PostgreSQL)"};
        final int[] role = {0}, size = {0};
        final List<String> sizes = new ArrayList<>(status.sizeLadder);
        box.addView(text(I18n.t("Vai trò"), 12, C.MUTED, false));
        final LinearLayout roleRow = new LinearLayout(act());
        box.addView(roleRow);
        redrawChips(roleRow, roleNames, role);
        box.addView(gap(12));
        box.addView(text(I18n.t("Cỡ máy"), 12, C.MUTED, false));
        final String[] sizeNames = new String[sizes.size()];
        for (int i = 0; i < sizes.size(); i++) sizeNames[i] = sizes.get(i).replace("Standard_", "");
        HorizontalScrollView hs = new HorizontalScrollView(act());
        hs.setHorizontalScrollBarEnabled(false);
        final LinearLayout sizeRow = new LinearLayout(act());
        hs.addView(sizeRow);
        box.addView(hs);
        redrawChips(sizeRow, sizeNames, size);
        box.addView(gap(14));
        box.addView(button(I18n.t("Tạo server"), C.CYAN, () -> {
            String n = name.getText().toString().trim().toLowerCase(Locale.US);
            if (!n.matches("^[a-z][a-z0-9-]{2,40}$")) { Store.say("Tên 3–41 ký tự: chữ thường, số, dấu gạch ngang"); return; }
            closeSheet();
            Net.call(this, ApiClient.get().infraCreate(new Models.InfraCreateRequest(n, roles[role[0]], sizes.get(size[0]))), (AuthModels.Msg m) -> {
                Store.say(m != null && m.message != null ? m.message : I18n.t("Đang tạo server"));
                load();
            });
        }));
    }

    private void redrawChips(final LinearLayout row, final String[] names, final int[] sel) {
        UI.chips(row, names, sel[0], false, i -> { sel[0] = i; redrawChips(row, names, sel); });
    }

    // ================================================================== khối giao diện nhỏ
    private View sheetRoot;

    /** Lớp phủ đáy màn hình (giống bảng chọn avatar); trả về vùng nội dung. */
    private LinearLayout sheet(String title, String sub) {
        closeSheet();
        final FrameLayout host = act().overlayHost();
        FrameLayout dim = new FrameLayout(act());
        dim.setBackgroundColor(UI.alpha(C.BG, 0.75f));
        dim.setOnClickListener(x -> closeSheet());
        LinearLayout box = new LinearLayout(act());
        box.setOrientation(LinearLayout.VERTICAL);
        box.setClickable(true);
        box.setPadding(UI.dp(20), UI.dp(20), UI.dp(20), UI.dp(28) + act().bottomInset());
        box.setBackground(UI.rect(C.CARD, C.STROKE, 1, 24));
        box.addView(text(title, 18, C.TEXT, true));
        if (sub != null) { box.addView(gap(4)); box.addView(text(sub, 12, C.MUTED, false)); }
        box.addView(gap(14));
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.BOTTOM);
        dim.addView(box, lp);
        host.addView(dim, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        sheetRoot = dim;
        return box;
    }

    private void closeSheet() {
        if (sheetRoot != null && sheetRoot.getParent() != null) ((ViewGroup) sheetRoot.getParent()).removeView(sheetRoot);
        sheetRoot = null;
    }

    @Override public void onDestroyView() { closeSheet(); super.onDestroyView(); }

    private LinearLayout card(int stroke) {
        LinearLayout c = new LinearLayout(act());
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(UI.dp(16), UI.dp(16), UI.dp(16), UI.dp(16));
        c.setBackground(UI.rect(C.CARD, stroke == C.STROKE ? C.STROKE : UI.alpha(stroke, 0.5f), 1, 20));
        return c;
    }

    private LinearLayout row() {
        LinearLayout r = new LinearLayout(act());
        r.setOrientation(LinearLayout.HORIZONTAL);
        r.setGravity(Gravity.CENTER_VERTICAL);
        return r;
    }

    /** Hàng nút tự xuống dòng khi hết chỗ (trước là cuộn ngang nên nút cuối bị cắt chữ). */
    private ViewGroup buttons(LinearLayout parent) {
        FlowLayout r = new FlowLayout(act());
        parent.addView(r, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        return r;
    }

    private TextView text(String s, float sp, int color, boolean bold) {
        TextView t = new TextView(act());
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(color);
        t.setTypeface(Typeface.create(bold ? "sans-serif-medium" : "sans-serif", Typeface.NORMAL));
        t.setLineSpacing(0, 1.15f);
        return t;
    }

    private TextView note(String s, int color) {
        TextView t = text(s, 12.5f, color, false);
        t.setPadding(UI.dp(12), UI.dp(10), UI.dp(12), UI.dp(10));
        t.setBackground(UI.rect(UI.alpha(color, 0.12f), UI.alpha(color, 0.35f), 1, 12));
        return t;
    }

    private TextView pill(String s, int color) {
        TextView t = text(s, 11, color, true);
        UI.pill(t, s, color);
        t.setPadding(UI.dp(10), UI.dp(4), UI.dp(10), UI.dp(4));
        return t;
    }

    private TextView button(String label, int color, Runnable onTap) {
        TextView b = text(label, 13, color, true);
        b.setGravity(Gravity.CENTER);
        b.setPadding(UI.dp(14), UI.dp(9), UI.dp(14), UI.dp(9));
        b.setBackground(UI.rect(UI.alpha(color, 0.14f), UI.alpha(color, 0.45f), 1, 12));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.rightMargin = UI.dp(8);
        lp.topMargin = UI.dp(6);
        b.setLayoutParams(lp);
        b.setOnClickListener(x -> onTap.run());
        return b;
    }

    private View gap(int dp) {
        View g = new View(act());
        g.setLayoutParams(new LinearLayout.LayoutParams(1, UI.dp(dp)));
        return g;
    }

    private static String join(List<String> l) {
        if (l == null) return "";
        StringBuilder sb = new StringBuilder();
        for (String x : l) { if (sb.length() > 0) sb.append(", "); sb.append(x); }
        return sb.toString();
    }

    private static String powerText(String p) {
        if (p == null) return I18n.t("không rõ");
        switch (p) {
            case "running": return "đang chạy";
            case "deallocated": return "đã tắt hẳn";
            case "stopped": return "đã dừng";
            case "starting": return "đang bật";
            case "stopping": case "deallocating": return "đang tắt";
            default: return p;
        }
    }

    private static String roleText(String r) {
        if ("Database".equals(r)) return "Cơ sở dữ liệu";
        if ("Web".equals(r)) return "Web server";
        if ("Docker".equals(r)) return "Docker";
        return I18n.t("Ứng dụng");
    }

    private static String statusText(String s) {
        if ("Success".equals(s)) return "Xong";
        if ("Failed".equals(s)) return "Lỗi";
        if ("Running".equals(s)) return "Đang chạy";
        if ("Rejected".equals(s)) return "Từ chối";
        return I18n.t("Chờ duyệt");
    }

    private static int statusColor(String s) {
        if ("Success".equals(s)) return C.GREEN;
        if ("Failed".equals(s)) return C.RED;
        if ("Running".equals(s)) return C.CYAN;
        return C.AMBER;
    }
}
