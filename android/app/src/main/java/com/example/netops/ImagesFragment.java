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
        long sum = 0;                                            // tổng dung lượng các image (ổ đĩa đang chiếm)
        if (r.items != null) for (Models.ImageItem m : r.items) sum += m.sizeBytes > 0 ? m.sizeBytes : parseSize(m.size);
        ((TextView) v(R.id.im_total)).setText(acr && r.totalSize != null ? r.totalSize : sum > 0 ? bytes(sum) : "—");
        String ago = r.syncedAt == null ? "—" : Fmt.ago(r.syncedAt);
        ((TextView) v(R.id.im_synced)).setText("now".equals(ago) ? I18n.t("vừa xong") : "—".equals(ago) ? ago : ago + I18n.t(" trước"));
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
            String pretty = Data.prettyName(repoShort, m.repository);
            ((TextView) it.findViewById(R.id.im_name)).setText(pretty.equals(repoShort) ? repoShort : pretty + " (" + repoShort + ")");
            String dg = m.digest == null ? "" : m.digest.length() > 19 ? m.digest.substring(0, 13) + "…" + m.digest.substring(m.digest.length() - 4) : m.digest;
            ((TextView) it.findViewById(R.id.im_digest)).setText(dg);
            UI.pill((TextView) it.findViewById(R.id.im_tag), m.tag, tile);
            boolean en = I18n.isEn();
            ((TextView) it.findViewById(R.id.im_size)).setText((en ? "Size  " : "Dung lượng  ") + (m.size == null ? "—" : m.size));
            ((TextView) it.findViewById(R.id.im_pushed)).setText((acr ? (en ? "Pushed  " : "Đẩy lên  ") : (en ? "Created  " : "Tạo  "))
                    + (m.pushedAt == null ? "—" : Fmt.ago(m.pushedAt) + I18n.t(" trước")));
            View dep = it.findViewById(R.id.im_deploy);
            if (NewDeploymentFragment.isSystemImage(m.repository)) {
                // image là bộ phận của chính NetOps (API, Web Admin, Caddy, PostgreSQL, SQL Server): không cho deploy bản mới
                dep.setAlpha(0.35f);
                setDeployLabel(dep, en ? "System image (NetOps)" : "Image hệ thống (NetOps)");
                dep.setOnClickListener(x -> Store.say(en ? "This image is part of NetOps itself and needs its own config"
                        : "Image này là bộ phận của chính NetOps, cần cấu hình riêng nên không deploy mới"));
            } else {
                dep.setAlpha(1f);
                dep.setOnClickListener(x -> nav().go("newdeploy", m.fullName));
            }
            list.addView(it);
        }
    }

    /** Đổi chữ trên nút Deploy Image (TextView đầu tiên tìm thấy trong nút). */
    private static void setDeployLabel(View v, String s) {
        if (v instanceof TextView) { ((TextView) v).setText(s); return; }
        if (v instanceof android.view.ViewGroup) {
            android.view.ViewGroup g = (android.view.ViewGroup) v;
            for (int i = 0; i < g.getChildCount(); i++) if (g.getChildAt(i) instanceof TextView) { ((TextView) g.getChildAt(i)).setText(s); return; }
        }
    }

    /** Docker ghi dung lượng theo hệ thập phân ("377MB", "25.9kB", "2.35GB") -> số byte. */
    static long parseSize(String s) {
        if (s == null) return 0;
        java.util.regex.Matcher m = java.util.regex.Pattern.compile("([0-9.]+)\\s*([kKMGT]?)B").matcher(s.trim());
        if (!m.find()) return 0;
        double v;
        try { v = Double.parseDouble(m.group(1)); } catch (NumberFormatException e) { return 0; }
        switch (m.group(2).toUpperCase(java.util.Locale.US)) {
            case "K": v *= 1e3; break;
            case "M": v *= 1e6; break;
            case "G": v *= 1e9; break;
            case "T": v *= 1e12; break;
        }
        return (long) v;
    }

    /** Hiển thị cùng kiểu với Docker (hệ thập phân) để dễ đối chiếu với lệnh docker system df. */
    private static String bytes(long b) {
        if (b >= 1_000_000_000L) return String.format(java.util.Locale.US, "%.2f GB", b / 1e9);
        if (b >= 1_000_000L) return String.format(java.util.Locale.US, "%.0f MB", b / 1e6);
        return String.format(java.util.Locale.US, "%.0f kB", b / 1e3);
    }
}
