package com.example.netops;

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
import java.util.List;

/**
 * Tao container moi tu 1 image: POST api/Containers/deploy (backend: docker pull + docker run qua SSH).
 * arg = ten day du cua image (vd "netopsprod.azurecr.io/web-api:latest") khi mo tu nut "Deploy Image".
 */
public class NewDeploymentFragment extends BaseFragment {
    private int imgIdx = 0, server = 0;
    private boolean heal = true, menuOpen = false, busy = false;
    private final List<Models.ImageItem> imgs = new ArrayList<>();
    private String wanted;

    @Override protected int layout() { return R.layout.fragment_newdeploy; }

    @Override protected void init() {
        wanted = arg();
        final View nameBox = v(R.id.nd_name_box);
        EditText name = v(R.id.nd_name);
        name.setOnFocusChangeListener((x, f) -> nameBox.setBackground(UI.rect(C.CARD, f ? UI.alpha(C.CYAN, 0.6f) : C.STROKE, 1, 16)));

        tap(R.id.nd_img_row, () -> { menuOpen = !menuOpen; render(); });
        tap(R.id.nd_srv0, () -> { server = 0; render(); });
        tap(R.id.nd_srv1, () -> { server = 1; render(); });
        tap(R.id.nd_heal, () -> { heal = !heal; render(); });
        tap(R.id.nd_deploy, this::deploy);

        if (Store.images != null) setImages(Store.images);
        render();
        Net.call(this, ApiClient.get().images(false), (Models.ImagesResp r) -> {
            if (r == null) return;
            Store.images = r;
            setImages(r);
            render();
        });
    }

    private void setImages(Models.ImagesResp r) {
        imgs.clear();
        if (r.items != null) imgs.addAll(r.items);
        if (wanted != null)
            for (int i = 0; i < imgs.size(); i++) if (wanted.equals(imgs.get(i).fullName)) imgIdx = i;
        if (imgIdx >= imgs.size()) imgIdx = 0;
    }

    private Models.ServerDto serverDto(int idx) {
        if (Session.overview == null || Session.overview.servers == null) return null;
        for (Models.ServerDto s : Session.overview.servers) if (s.id == idx + 1) return s;
        return null;
    }

    private void deploy() {
        if (busy) return;
        if (!Session.canOperate()) { Store.say(I18n.t("Vai trò Viewer không được deploy")); return; }
        if (imgs.isEmpty()) { Store.say(I18n.t("Chưa có image nào")); return; }
        String name = ((EditText) v(R.id.nd_name)).getText().toString().trim();
        String ports = ((EditText) v(R.id.nd_ports)).getText().toString().trim();
        if (!name.matches("[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}")) { Store.say("Tên container: chữ, số, - _ . (không dấu cách)"); return; }

        Models.DeployRequest req = new Models.DeployRequest();
        req.serverId = server + 1;
        req.name = name;
        req.image = imgs.get(imgIdx).fullName;
        req.ports = new ArrayList<>();
        if (!ports.isEmpty()) req.ports.addAll(Arrays.asList(ports.replace(" ", "").split(",")));
        req.autoHeal = heal;

        busy = true;
        ((TextView) ((LinearLayout) v(R.id.nd_deploy)).getChildAt(1)).setText("Deploying…");
        Store.say("Pulling " + req.image + I18n.t(" on Server ") + req.serverId + "…");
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

    private void render() {
        TextView imgText = v(R.id.nd_img_text);
        if (imgs.isEmpty()) {
            imgText.setText(I18n.t("loading images…"));
            UI.pill((TextView) v(R.id.nd_img_tag), "—", C.MUTED);
        } else {
            Models.ImageItem img = imgs.get(imgIdx);
            imgText.setText(shortRepo(img.repository));
            UI.pill((TextView) v(R.id.nd_img_tag), img.tag, Data.tileOf(img.repository, img.repository));
        }

        LinearLayout menu = v(R.id.nd_menu);
        menu.setVisibility(menuOpen && !imgs.isEmpty() ? View.VISIBLE : View.GONE);
        menu.removeAllViews();
        for (int i = 0; i < imgs.size(); i++) {
            final int idx = i;
            Models.ImageItem m = imgs.get(i);
            View row = UI.inflate(menu, R.layout.item_menu_row);
            TextView n = row.findViewById(R.id.mr_name);
            n.setText(shortRepo(m.repository));
            n.setTextColor(i == imgIdx ? C.CYAN : C.TEXT);
            n.setTypeface(null, i == imgIdx ? android.graphics.Typeface.BOLD : android.graphics.Typeface.NORMAL);
            UI.pill((TextView) row.findViewById(R.id.mr_tag), m.tag, Data.tileOf(m.repository, m.repository));
            row.setOnClickListener(x -> { imgIdx = idx; menuOpen = false; render(); });
            menu.addView(row);
        }

        int[] cards = {R.id.nd_srv0, R.id.nd_srv1}, tiles = {R.id.nd_srv0_tile, R.id.nd_srv1_tile};
        int[] icons = {R.id.nd_srv0_icon, R.id.nd_srv1_icon}, chks = {R.id.nd_srv0_chk, R.id.nd_srv1_chk};
        int[] chkIcons = {R.id.nd_srv0_chkicon, R.id.nd_srv1_chkicon}, names = {R.id.nd_srv0_name, R.id.nd_srv1_name};
        int[] frees = {R.id.nd_srv0_free, R.id.nd_srv1_free}, bars = {R.id.nd_srv0_bar, R.id.nd_srv1_bar};
        for (int i = 0; i < 2; i++) {
            boolean sel = server == i;
            Models.ServerDto sd = serverDto(i);
            View card = v(cards[i]);
            card.setBackground(UI.rect(sel ? C.FIELD : C.CARD, sel ? C.CYAN : C.STROKE, sel ? 1.5f : 1, 18));
            if (sel) UI.glow(card, UI.alpha(C.CYAN, 0.4f), 10, 18); else UI.noGlow(card);
            UI.tint(v(tiles[i]), sel ? C.CYAN : C.MUTED, 12);
            UI.icon((ImageView) v(icons[i]), "server", sel ? C.CYAN : C.MUTED);
            v(chks[i]).setBackground(sel ? UI.grad(0, true, true) : UI.oval(0, C.STROKE, 2));
            v(chkIcons[i]).setVisibility(sel ? View.VISIBLE : View.GONE);
            ((TextView) v(names[i])).setText(sd != null ? sd.name : "Server " + (i + 1));
            float used = sd != null ? (float) (sd.ram / 100.0) : 0f;
            ((TextView) v(frees[i])).setText(sd != null && sd.ramTotalMb > 0
                    ? String.format(java.util.Locale.US, I18n.t("%.1f GB RAM free"), sd.ramFreeMb / 1024.0) : "RAM —");
            View bar = v(bars[i]);
            bar.setBackground(UI.rect(used < 0.7f ? C.GREEN : used < 0.9f ? C.AMBER : C.RED, 0, 0, 3));
            UI.fill(bar, used);
        }

        View box = v(R.id.nd_heal_box);
        box.setBackground(heal ? UI.grad(8, true, false) : UI.rect(0, C.STROKE, 2, 8));
        v(R.id.nd_heal_chk).setVisibility(heal ? View.VISIBLE : View.GONE);
    }

    private static String shortRepo(String r) { return r == null ? "" : r.contains("/") ? r.substring(r.lastIndexOf('/') + 1) : r; }
}
