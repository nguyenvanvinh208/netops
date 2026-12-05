package com.example.netops;

import android.text.Editable;
import android.text.TextWatcher;
import android.view.View;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.AuthModels;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

/**
 * Tạo container mới: POST api/Containers/deploy (backend: docker pull + docker run qua SSH).
 * - Image: nhóm "phổ biến" (kéo từ Docker Hub) + ô tự nhập + nhóm "image hệ thống" (đang dùng bởi NetOps, chỉ để tham khảo).
 * - Server: lấy động từ hệ thống (mọi server đang giám sát), mặc định chọn máy KHÔNG chạy NetOps API.
 * - Tên container tự gợi ý theo image; cổng host tự chọn cổng trống; báo trùng cổng trước khi deploy.
 * arg = tên đầy đủ của image (vd "nginx:alpine") khi mở từ màn Images.
 */
public class NewDeploymentFragment extends BaseFragment {
    /** image gợi ý: {tên, cổng trong container (rỗng = không mở cổng), mô tả VI, mô tả EN} */
    private static final String[][] POPULAR = {
            {"nginx:alpine", "80", "Web server nhẹ", "Lightweight web server"},
            {"httpd:alpine", "80", "Apache web server", "Apache web server"},
            {"adminer:latest", "8080", "Trang web quản lý database", "Web UI to manage databases"},
            {"redis:alpine", "6379", "Cache / key-value", "Cache / key-value store"},
    };
    private static final int API_SERVER_ID = 1;   // Server 1 luôn là máy chạy NetOps API
    /** image chạy 1 lần rồi tự thoát (không có tiến trình chạy lâu): không tự bật lại, không Auto-Healing */
    private static final String[] ONE_SHOT = {"hello-world", "busybox", "alpine", "ubuntu", "debian"};

    private boolean oneShot() {
        String b = base(image);
        for (String o : ONE_SHOT) if (o.equals(b)) return true;
        return false;
    }

    private String image = "nginx:alpine";
    private int serverId = -1;
    private boolean heal = true, menuOpen = false, busy = false, nameEdited = false, portEdited = false, settingText = false;
    private final List<Models.ImageItem> serverImgs = new ArrayList<>();
    private final List<Models.ContainerItem> existing = new ArrayList<>();   // container đang có (để tránh trùng tên/cổng)

    @Override protected int layout() { return R.layout.fragment_newdeploy; }

    @Override protected void init() {
        String wanted = arg();
        if (wanted != null && !wanted.isEmpty()) image = wanted;

        final View nameBox = v(R.id.nd_name_box);
        EditText name = v(R.id.nd_name);
        name.setOnFocusChangeListener((x, f) -> nameBox.setBackground(UI.rect(C.CARD, f ? UI.alpha(C.CYAN, 0.6f) : C.STROKE, 1, 16)));
        name.addTextChangedListener(watcher(() -> nameEdited = true));
        EditText ports = v(R.id.nd_ports);
        ports.addTextChangedListener(watcher(() -> { portEdited = true; checkPorts(); }));

        tap(R.id.nd_img_row, () -> { menuOpen = !menuOpen; render(); });
        tap(R.id.nd_heal, () -> {
            if (oneShot()) { Store.say(I18n.isEn() ? "This image runs once and exits – Auto-Healing would restart it forever" : "Image này chạy một lần rồi tự thoát – bật Auto-Healing sẽ làm nó bật/tắt liên tục"); return; }
            heal = !heal; render();
        });
        tap(R.id.nd_deploy, this::deploy);

        serverId = defaultServer();
        heal = !oneShot();
        if (Store.images != null) setImages(Store.images);
        suggest();
        render();
        Net.call(this, ApiClient.get().containers(null), (Models.ContainerList r) -> {
            if (r == null || r.items == null) return;
            existing.clear();
            existing.addAll(r.items);
            suggest();
        });
        Net.call(this, ApiClient.get().images(false), (Models.ImagesResp r) -> {
            if (r == null) return;
            Store.images = r;
            setImages(r);
            render();
        });
    }

    // ------------------------------------------------------------------ dữ liệu

    private List<Models.ServerDto> servers() {
        List<Models.ServerDto> l = new ArrayList<>();
        if (Session.overview != null && Session.overview.servers != null) l.addAll(Session.overview.servers);
        return l;
    }

    private Models.ServerDto server(int id) {
        for (Models.ServerDto s : servers()) if (s.id == id) return s;
        return null;
    }

    /** Máy online, không chạy API, còn nhiều RAM trống nhất; không có thì lấy máy đầu tiên. */
    private int defaultServer() {
        Models.ServerDto best = null;
        for (Models.ServerDto s : servers()) {
            if (s.id == API_SERVER_ID || "Offline".equalsIgnoreCase(s.status)) continue;
            if (best == null || s.ramFreeMb > best.ramFreeMb) best = s;
        }
        if (best != null) return best.id;
        List<Models.ServerDto> all = servers();
        return all.isEmpty() ? API_SERVER_ID : all.get(0).id;
    }

    private void setImages(Models.ImagesResp r) {
        serverImgs.clear();
        if (r.items != null) serverImgs.addAll(r.items);
    }

    static boolean isSystemImage(String repo) {
        String r = repo == null ? "" : repo.toLowerCase(Locale.US);
        return r.contains("netops") || r.endsWith("caddy") || r.endsWith("postgres") || r.contains("mssql");
    }

    private static String base(String img) {
        String r = img;
        int at = r.indexOf('@'); if (at > 0) r = r.substring(0, at);
        int colon = r.lastIndexOf(':'), slash = r.lastIndexOf('/');
        if (colon > slash) r = r.substring(0, colon);
        if (slash >= 0) r = r.substring(slash + 1);
        return r.replaceAll("[^a-zA-Z0-9_.-]", "-");
    }

    private static String innerPort(String img) {
        String b = base(img);
        for (String[] p : POPULAR) if (base(p[0]).equals(b)) return p[1];
        if (b.contains("nginx") || b.contains("httpd")) return "80";
        return "";
    }

    /** Tên container và các cổng host đang dùng trên 1 server (lấy từ Overview). */
    private Set<String> namesOn(int sid) {
        Set<String> s = new HashSet<>();
        for (Models.ContainerItem c : existing) if (c.serverId == sid) s.add(c.name);
        if (Session.overview != null && Session.overview.containers != null)
            for (Models.ContainerDto c : Session.overview.containers) if (c.serverId == sid) s.add(c.name);
        return s;
    }

    /** cổng host -> tên container đang dùng nó */
    private java.util.Map<String, String> portsOn(int sid) {
        java.util.Map<String, String> m = new java.util.HashMap<>();
        for (Models.ContainerItem c : existing) {
            if (c.serverId != sid || c.ports == null) continue;
            for (String p : c.ports.split(",")) {                 // "0.0.0.0:8888->80/tcp"
                int arrow = p.indexOf("->");
                if (arrow < 0) continue;
                String host = p.substring(0, arrow);
                m.put(host.substring(host.lastIndexOf(':') + 1).trim(), c.name);
            }
        }
        return m;
    }

    // ------------------------------------------------------------------ gợi ý tên + cổng

    private void suggest() {
        settingText = true;
        if (!nameEdited) {
            Set<String> used = namesOn(serverId);
            String b = base(image);
            int n = 1;
            while (used.contains(b + "-" + n)) n++;
            ((EditText) v(R.id.nd_name)).setText(b + "-" + n);
        }
        if (!portEdited) {
            String inner = innerPort(image);
            String text = "";
            if (!inner.isEmpty()) {
                java.util.Map<String, String> used = portsOn(serverId);
                // web (cổng 80 trong) -> mở ra cổng 8888 cho khỏi đụng cổng 80 của máy;
                // dịch vụ khác (redis 6379, adminer 8080...) -> giữ đúng số cổng quen thuộc nếu còn trống
                int host = "80".equals(inner) ? 8888 : Integer.parseInt(inner);
                while (used.containsKey(String.valueOf(host))) host++;
                text = host + ":" + inner;
            }
            ((EditText) v(R.id.nd_ports)).setText(text);
        }
        settingText = false;                       // setText ở trên không tính là người dùng sửa
        checkPorts();
    }

    /** Trả về câu báo trùng cổng (null nếu không trùng) và hiện dưới ô cổng. */
    private String checkPorts() {
        TextView warn = v(R.id.nd_port_warn);
        String ports = ((EditText) v(R.id.nd_ports)).getText().toString().replace(" ", "");
        java.util.Map<String, String> used = portsOn(serverId);
        Models.ServerDto sd = server(serverId);
        String sname = sd != null ? sd.name : "Server " + serverId;
        if (!ports.isEmpty())
            for (String p : ports.split(",")) {
                String host = p.contains(":") ? p.substring(0, p.lastIndexOf(':')) : p;
                host = host.contains(":") ? host.substring(host.lastIndexOf(':') + 1) : host;
                if (used.containsKey(host)) {
                    String msg = I18n.isEn()
                            ? "Port " + host + " on " + sname + " is already used by " + used.get(host)
                            : "Cổng " + host + " trên " + sname + " đã được container " + used.get(host) + " dùng";
                    warn.setText("⚠ " + msg);
                    warn.setTextColor(C.RED);
                    return msg;
                }
            }
        warn.setTextColor(C.MUTED);
        if (oneShot() && ports.isEmpty()) {
            warn.setText(I18n.isEn()
                    ? "ℹ This image runs once, prints its output and stops. NetOps won't restart it or raise alerts. See the output in the container's Logs."
                    : "ℹ Image này chạy một lần, in kết quả rồi tự dừng. NetOps sẽ không tự bật lại và không báo lỗi. Xem kết quả trong Logs của container.");
            return null;
        }
        warn.setText(ports.isEmpty()
                ? (I18n.isEn() ? "No port opened (container is not reachable from outside)" : "Không mở cổng (container không truy cập được từ bên ngoài)")
                : (I18n.isEn() ? "Open http://<server IP>:" : "Mở http://<IP server>:") + ports.split(":")[0] + (I18n.isEn() ? " after deploying" : " sau khi deploy"));
        return null;
    }

    // ------------------------------------------------------------------ deploy

    private void deploy() {
        if (busy) return;
        if (!Session.canOperate()) { Store.say(I18n.t("Vai trò Viewer không được deploy")); return; }
        String name = ((EditText) v(R.id.nd_name)).getText().toString().trim();
        String ports = ((EditText) v(R.id.nd_ports)).getText().toString().trim();
        if (image == null || image.trim().isEmpty()) { Store.say(I18n.t("Chưa có image nào")); return; }
        if (!name.matches("[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}")) { Store.say(I18n.t("Tên container: chữ, số, - _ . (không dấu cách)")); return; }
        if (namesOn(serverId).contains(name)) {
            Store.say(I18n.isEn() ? "A container named " + name + " already exists on this server" : "Đã có container tên " + name + " trên server này");
            return;
        }
        String clash = checkPorts();
        if (clash != null) { Store.say(clash); return; }

        Models.DeployRequest req = new Models.DeployRequest();
        req.serverId = serverId;
        req.name = name;
        req.image = image.trim();
        req.ports = new ArrayList<>();
        if (!ports.isEmpty()) req.ports.addAll(Arrays.asList(ports.replace(" ", "").split(",")));
        req.autoHeal = heal && !oneShot();
        req.restartPolicy = oneShot() ? "no" : "unless-stopped";

        busy = true;
        ((TextView) ((LinearLayout) v(R.id.nd_deploy)).getChildAt(1)).setText("Deploying…");
        Store.say("Pulling " + req.image + " → " + (server(serverId) != null ? server(serverId).name : "Server " + serverId) + "…");
        Net.call(this, ApiClient.get().deploy(req), (AuthModels.Msg m) -> {
            busy = false;
            Store.say(m != null && m.message != null ? m.message : "Deployed");
            nav().replace("containers");
        }, (code, msg) -> {
            busy = false;
            ((TextView) ((LinearLayout) v(R.id.nd_deploy)).getChildAt(1)).setText(I18n.t("Execute Deploy"));
            Store.say(msg);
        });
    }

    // ------------------------------------------------------------------ giao diện

    private void pick(String img) {
        image = img;
        heal = !oneShot();
        menuOpen = false;
        suggest();
        render();
    }

    private void render() {
        // ô image đang chọn
        ((TextView) v(R.id.nd_img_text)).setText(image);
        String tag = image.contains(":") && image.lastIndexOf(':') > image.lastIndexOf('/') ? image.substring(image.lastIndexOf(':') + 1) : "latest";
        UI.pill((TextView) v(R.id.nd_img_tag), tag, Data.tileOf(image, image));

        LinearLayout menu = v(R.id.nd_menu);
        menu.setVisibility(menuOpen ? View.VISIBLE : View.GONE);
        menu.removeAllViews();
        if (menuOpen) buildMenu(menu);

        renderServers();

        View box = v(R.id.nd_heal_box);
        box.setBackground(heal ? UI.grad(8, true, false) : UI.rect(0, C.STROKE, 2, 8));
        v(R.id.nd_heal_chk).setVisibility(heal ? View.VISIBLE : View.GONE);
    }

    private void buildMenu(LinearLayout menu) {
        menu.addView(header(I18n.isEn() ? "Popular images (pulled from Docker Hub)" : "Image phổ biến (kéo từ Docker Hub)"));
        for (String[] p : POPULAR) menu.addView(row(p[0], I18n.isEn() ? p[3] : p[2], C.CYAN, () -> pick(p[0])));

        // ô tự nhập
        LinearLayout custom = new LinearLayout(act());
        custom.setOrientation(LinearLayout.HORIZONTAL);
        custom.setGravity(android.view.Gravity.CENTER_VERTICAL);
        custom.setPadding(UI.dp(14), UI.dp(6), UI.dp(10), UI.dp(6));
        final EditText et = new EditText(act());
        et.setHint(I18n.isEn() ? "Other image, e.g. mysql:8 or user/app:1.0" : "Image khác, vd mysql:8 hoặc user/app:1.0");
        et.setTextSize(13); et.setTextColor(C.TEXT); et.setHintTextColor(C.DIM);
        et.setBackground(null); et.setSingleLine(true);
        et.setInputType(android.text.InputType.TYPE_CLASS_TEXT | android.text.InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        custom.addView(et, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        TextView use = new TextView(act());
        use.setText(I18n.isEn() ? "Use" : "Dùng");
        use.setTextColor(C.CYAN); use.setTextSize(13);
        use.setPadding(UI.dp(10), UI.dp(6), UI.dp(6), UI.dp(6));
        use.setOnClickListener(x -> {
            String s = et.getText().toString().trim().toLowerCase(Locale.US);
            if (!s.matches("[a-z0-9][a-z0-9._/:@-]{1,200}")) { Store.say(I18n.isEn() ? "Invalid image name" : "Tên image không hợp lệ"); return; }
            if (!s.contains(":") && !s.contains("@")) s += ":latest";
            pick(s);
        });
        custom.addView(use);
        custom.setBackground(UI.rect(C.FIELD, C.STROKE, 1, 12));
        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        clp.setMargins(UI.dp(10), UI.dp(4), UI.dp(10), UI.dp(8));
        menu.addView(custom, clp);

        // image đang có trên server
        List<Models.ImageItem> apps = new ArrayList<>(), sys = new ArrayList<>();
        for (Models.ImageItem m : serverImgs) (isSystemImage(m.repository) ? sys : apps).add(m);
        if (!apps.isEmpty()) {
            menu.addView(header(I18n.isEn() ? "Already on the servers" : "Đã có sẵn trên server"));
            for (Models.ImageItem m : apps) {
                String full = m.repository + ":" + m.tag;
                menu.addView(row(full, m.size, C.TEXT, () -> pick(full)));
            }
        }
        if (!sys.isEmpty()) {
            menu.addView(header(I18n.isEn() ? "System images (used by NetOps)" : "Image hệ thống (đang dùng bởi NetOps)"));
            for (Models.ImageItem m : sys) {
                String full = m.repository + ":" + m.tag;
                menu.addView(row(full, I18n.isEn() ? "needs NetOps config, not for new deployments" : "cần cấu hình riêng của NetOps, không dùng để deploy mới",
                        C.DIM, () -> Store.say(I18n.isEn() ? "This image is part of NetOps itself" : "Image này là một phần của chính NetOps")));
            }
        }
    }

    private TextView header(String s) {
        TextView t = new TextView(act());
        t.setText(s);
        t.setTextSize(11); t.setTextColor(C.MUTED);
        t.setPadding(UI.dp(14), UI.dp(10), UI.dp(14), UI.dp(4));
        return t;
    }

    private View row(String title, String sub, int color, Runnable onTap) {
        LinearLayout r = new LinearLayout(act());
        r.setOrientation(LinearLayout.VERTICAL);
        r.setPadding(UI.dp(14), UI.dp(8), UI.dp(14), UI.dp(8));
        boolean sel = title.equals(image);
        TextView a = new TextView(act());
        a.setText(title); a.setTextSize(14);
        a.setTextColor(sel ? C.CYAN : color);
        a.setTypeface(null, sel ? android.graphics.Typeface.BOLD : android.graphics.Typeface.NORMAL);
        r.addView(a);
        if (sub != null && !sub.isEmpty()) {
            TextView b = new TextView(act());
            b.setText(sub); b.setTextSize(11); b.setTextColor(C.DIM);
            r.addView(b);
        }
        r.setOnClickListener(x -> onTap.run());
        return r;
    }

    private void renderServers() {
        LinearLayout list = v(R.id.nd_srv_list);
        list.removeAllViews();
        List<Models.ServerDto> all = servers();
        if (all.isEmpty()) {
            list.addView(header(I18n.isEn() ? "No server data yet – open Overview first" : "Chưa có dữ liệu server – mở Tổng quan trước"));
        }
        LinearLayout rowL = null;
        for (int i = 0; i < all.size(); i++) {
            if (i % 2 == 0) {
                rowL = new LinearLayout(act());
                rowL.setOrientation(LinearLayout.HORIZONTAL);
                rowL.setDividerDrawable(androidx.core.content.ContextCompat.getDrawable(act(), R.drawable.gap_12));
                rowL.setShowDividers(LinearLayout.SHOW_DIVIDER_MIDDLE);
                list.addView(rowL);
            }
            final Models.ServerDto sd = all.get(i);
            View card = UI.inflate(rowL, R.layout.item_deploy_server);
            bindServer(card, sd);
            rowL.addView(card);
        }
        if (rowL != null && all.size() % 2 == 1) {                 // ô trống cho cân 2 cột
            View sp = new View(act());
            rowL.addView(sp, new LinearLayout.LayoutParams(0, 1, 1));
        }

        TextView warn = v(R.id.nd_srv_warn);
        boolean onApi = serverId == API_SERVER_ID;
        warn.setVisibility(onApi ? View.VISIBLE : View.GONE);
        warn.setText(I18n.isEn()
                ? "⚠ This VM runs the NetOps API. A heavy container here can slow down the whole system."
                : "⚠ Máy này đang chạy NetOps API. Container nặng ở đây có thể làm chậm cả hệ thống.");
    }

    private void bindServer(View card, final Models.ServerDto sd) {
        boolean sel = sd.id == serverId;
        boolean online = !"Offline".equalsIgnoreCase(sd.status);
        card.setBackground(UI.rect(sel ? C.FIELD : C.CARD, sel ? C.CYAN : C.STROKE, sel ? 1.5f : 1, 18));
        if (sel) UI.glow(card, UI.alpha(C.CYAN, 0.4f), 10, 18); else UI.noGlow(card);
        card.setAlpha(online ? 1f : 0.5f);
        UI.tint(card.findViewById(R.id.srv_tile), sel ? C.CYAN : C.MUTED, 12);
        UI.icon((ImageView) card.findViewById(R.id.srv_icon), "server", sel ? C.CYAN : C.MUTED);
        card.findViewById(R.id.srv_chk).setBackground(sel ? UI.grad(0, true, true) : UI.oval(0, C.STROKE, 2));
        card.findViewById(R.id.srv_chkicon).setVisibility(sel ? View.VISIBLE : View.GONE);
        ((TextView) card.findViewById(R.id.srv_name)).setText(sd.name);
        String free = !online ? "Offline"
                : sd.ramTotalMb > 0 ? String.format(Locale.US, I18n.t("%.1f GB RAM free"), sd.ramFreeMb / 1024.0) : "RAM —";
        if (sd.id == API_SERVER_ID) free += I18n.isEn() ? " · runs API" : " · chạy API";
        ((TextView) card.findViewById(R.id.srv_free)).setText(free);
        float used = (float) (sd.ram / 100.0);
        View bar = card.findViewById(R.id.srv_bar);
        bar.setBackground(UI.rect(used < 0.7f ? C.GREEN : used < 0.9f ? C.AMBER : C.RED, 0, 0, 3));
        UI.fill(bar, online ? used : 0f);
        card.setOnClickListener(x -> {
            if (!online) { Store.say(I18n.isEn() ? sd.name + " is offline" : sd.name + " đang offline"); return; }
            serverId = sd.id;
            suggest();
            render();
        });
    }

    private TextWatcher watcher(final Runnable onUserEdit) {
        return new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int a, int b, int c) {}
            @Override public void onTextChanged(CharSequence s, int a, int b, int c) {}
            @Override public void afterTextChanged(Editable e) { if (!settingText) onUserEdit.run(); }
        };
    }
}
