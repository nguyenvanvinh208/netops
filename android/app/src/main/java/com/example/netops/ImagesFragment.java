package com.example.netops;

import android.view.View;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;

/** Image trong Azure Container Registry (GET api/Images). Chua cau hinh ACR thi hien image co tren cac server. */
public class ImagesFragment extends BaseFragment {
    @Override protected int layout() { return R.layout.fragment_images; }

    @Override protected void init() {
        ((TextView) v(R.id.hdr_title)).setText("Containers");
        ((TextView) v(R.id.hdr_sub)).setText(I18n.t("Container images · loading…"));
        tap(R.id.hdr_add, () -> nav().go("newdeploy"));
        UI.segmented((LinearLayout) v(R.id.seg_img), new String[]{"Containers", "Images"}, 1, i -> { if (i == 0) nav().replace("containers"); });
        tap(R.id.im_sync, () -> load(true));
        if (Store.images != null) render(Store.images);
        load(false);
    }

    private void load(final boolean refresh) {
        if (refresh) Store.say(I18n.t("Syncing registry…"));
        Net.call(this, ApiClient.get().images(refresh), (Models.ImagesResp r) -> {
            if (r == null) return;
            Store.images = r;
            render(r);
            if (refresh) Store.say(I18n.t("Registry synced · ") + r.count + " images");
        });
    }

    private void render(Models.ImagesResp r) {
        boolean acr = "acr".equals(r.source);
        ((TextView) v(R.id.hdr_sub)).setText((acr ? "Azure Container Registry" : I18n.t("Images on servers")) + " · " + r.count + " images");
        ((TextView) v(R.id.im_reg_title)).setText(acr ? "Azure Container Registry" : I18n.t("Local Docker (servers)"));
        ((TextView) v(R.id.im_reg_host)).setText(r.registry != null ? r.registry : "—");
        UI.pill((TextView) v(R.id.im_reg_status), r.online ? "Online" : "Fallback", r.online ? C.GREEN : C.AMBER);
        ((TextView) v(R.id.im_count)).setText(String.valueOf(r.count));
        ((TextView) v(R.id.im_total)).setText(acr ? r.totalSize : "—");
        ((TextView) v(R.id.im_synced)).setText(Fmt.ago(r.syncedAt).equals("now") ? "just now" : Fmt.ago(r.syncedAt) + " ago");
        if (r.error != null) Store.say(r.error);

        LinearLayout list = v(R.id.im_list);
        list.removeAllViews();
        if (r.items == null) return;
        for (final Models.ImageItem m : r.items) {
            int tile = Data.tileOf(m.repository, m.repository);
            View it = UI.inflate(list, R.layout.item_image);
            UI.tint(it.findViewById(R.id.im_tile), tile, 14);
            UI.icon((ImageView) it.findViewById(R.id.im_icon), Data.iconOf(m.repository, m.repository), tile);
            String repoShort = m.repository.contains("/") ? m.repository.substring(m.repository.lastIndexOf('/') + 1) : m.repository;
            ((TextView) it.findViewById(R.id.im_name)).setText(repoShort);
            String dg = m.digest == null ? "" : m.digest.length() > 19 ? m.digest.substring(0, 13) + "…" + m.digest.substring(m.digest.length() - 4) : m.digest;
            ((TextView) it.findViewById(R.id.im_digest)).setText(dg);
            UI.pill((TextView) it.findViewById(R.id.im_tag), m.tag, tile);
            ((TextView) it.findViewById(R.id.im_size)).setText("Size  " + (m.size == null ? "—" : m.size));
            ((TextView) it.findViewById(R.id.im_pushed)).setText((acr ? "Pushed  " : "Created  ") + (m.pushedAt == null ? "—" : Fmt.ago(m.pushedAt) + I18n.t(" ago")));
            it.findViewById(R.id.im_deploy).setOnClickListener(x -> nav().go("newdeploy", m.fullName));
            list.addView(it);
        }
    }
}
