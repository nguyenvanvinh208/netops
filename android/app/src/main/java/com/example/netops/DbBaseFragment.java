package com.example.netops;

import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;

import java.util.ArrayList;
import java.util.List;

/**
 * Khung chung 3 man Database: tieu de + segmented (Tracker / Restore / Config) + chip chon DB.
 * Danh sach DB lay tu GET api/Databases (do that trong container PostgreSQL / SQL Server tren Server 2).
 */
public abstract class DbBaseFragment extends BaseFragment {
    protected abstract int tabIndex();
    protected abstract String subtitle(Models.DbInfo db);
    protected abstract void bind(Models.DbInfo db);

    protected Models.DbInfo db() {
        if (Store.dbs == null || Store.dbs.isEmpty()) return null;
        if (Store.dbSel >= Store.dbs.size()) Store.dbSel = 0;
        return Store.dbs.get(Store.dbSel);
    }

    @Override protected void init() {
        refresh();
        reloadDbs();
        listen("backup", p -> {
            com.google.gson.JsonObject o = p != null && p.isJsonObject() ? p.getAsJsonObject() : null;
            if (o != null && o.has("message")) Store.say(o.get("message").getAsString());
            reloadDbs();
        });
    }

    /** Tải lại trạng thái DB từ API rồi vẽ lại. */
    protected void reloadDbs() {
        Net.call(this, ApiClient.get().databases(), (List<Models.DbInfo> list) -> {
            Store.dbs = list != null ? list : new ArrayList<>();
            refresh();
        });
    }

    protected void refresh() {
        final String[] routes = {"database", "restore", "backupcfg"};
        UI.segmented((LinearLayout) v(R.id.seg_db), new String[]{"Tracker", "Restore Points", "Config"}, tabIndex(), i -> nav().replace(routes[i]));
        List<String> names = new ArrayList<>();
        for (Models.DbInfo d : Store.dbs) names.add(d.name);
        if (names.isEmpty()) { names.add("PostgreSQL"); names.add("SQL Server"); }
        UI.chips((LinearLayout) v(R.id.chips_db), names.toArray(new String[0]), Math.min(Store.dbSel, names.size() - 1), true,
                i -> { Store.dbSel = i; refresh(); onDbChanged(); });
        Models.DbInfo db = db();
        ((TextView) v(R.id.hdr_sub)).setText(db == null ? "loading…" : subtitle(db));
        if (db != null) bind(db);
    }

    /** Đổi DB đang chọn (màn Restore cần tải lại danh sách bản backup). */
    protected void onDbChanged() {}

    /** Kiểu nút [icon, chữ] dùng chung. */
    static void styleBtn(android.view.View box, String icon, int color, String text, boolean filled, float r) {
        android.view.ViewGroup g = (android.view.ViewGroup) box;
        UI.icon((android.widget.ImageView) g.getChildAt(0), icon, filled ? C.ON_CYAN : color);
        TextView t = (TextView) g.getChildAt(1);
        t.setText(text);
        t.setTextColor(filled ? C.ON_CYAN : color);
        box.setBackground(filled ? UI.grad(r, false, false) : UI.rect(UI.alpha(color, 0.12f), UI.alpha(color, 0.5f), 1, r));
    }

    static String storageName(String s) {
        if ("Local".equals(s)) return "Local disk";
        if ("AzureCool".equals(s)) return "Azure Cool";
        return "Azure Blob";
    }
}
