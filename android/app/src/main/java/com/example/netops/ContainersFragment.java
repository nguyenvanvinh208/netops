package com.example.netops;

import android.text.Editable;
import android.text.TextWatcher;
import android.view.View;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

import java.util.ArrayList;
import java.util.List;

/** Danh sach container that tren moi server (GET api/Containers), loc theo server + tim kiem, Start/Stop/Restart that. */
public class ContainersFragment extends BaseFragment {
    private String query = "";

    @Override protected int layout() { return R.layout.fragment_containers; }

    @Override protected void init() {
        ((TextView) v(R.id.hdr_title)).setText("Containers");
        tap(R.id.hdr_add, () -> nav().go("newdeploy"));
        EditText s = v(R.id.ct_search);
        s.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence a, int b, int c, int d) {}
            @Override public void onTextChanged(CharSequence a, int b, int c, int d) {}
            @Override public void afterTextChanged(Editable e) { query = e.toString(); renderList(); }
        });
        render();
        load();
        listen("container", p -> load());     // ai đó vừa start/stop/deploy
        listen("metrics", p -> load());       // số liệu mới mỗi chu kỳ giám sát
        listen("healing", p -> load());       // auto-healing vừa bật lại container
        every(Store.pollMs() * 2, () -> { if (!com.example.netops.net.Realtime.get().isConnected()) load(); });
    }

    static String[] serverChips() {
        List<String> names = new ArrayList<>();
        names.add(I18n.t("All servers"));
        if (Session.overview != null && Session.overview.servers != null && !Session.overview.servers.isEmpty())
            for (Models.ServerDto sd : Session.overview.servers) names.add(sd.name);
        else { names.add("Server 1"); names.add("Server 2"); }
        return names.toArray(new String[0]);
    }

    private void load() {
        Net.call(this, ApiClient.get().containers(null), (Models.ContainerList r) -> {
            Store.containers = r != null && r.items != null ? r.items : new ArrayList<>();
            renderList();
        });
    }

    private void render() {
        UI.segmented((LinearLayout) v(R.id.seg_cont), new String[]{"Containers", "Images"}, 0, i -> { if (i == 1) nav().replace("images"); });
        String[] chips = serverChips();
        if (Store.contServer >= chips.length) Store.contServer = 0;
        UI.chips((LinearLayout) v(R.id.chips_cont), chips, Store.contServer, false,
                i -> { Store.contServer = i; render(); });
        renderList();
    }

    private void renderList() {
        int running = 0;
        for (Models.ContainerItem c : Store.containers) if (c.running()) running++;
        ((TextView) v(R.id.hdr_sub)).setText(Store.ENV_NAMES[Store.env] + " · " + running + " running");
        LinearLayout list = v(R.id.ct_list);
        list.removeAllViews();
        int n = 0;
        String q = query.trim().toLowerCase();
        for (final Models.ContainerItem c : Store.containers) {
            boolean serverOk = Store.contServer == 0 || c.serverId == Store.contServer;
            String pretty = Data.prettyName(c.name, c.image);
            boolean textOk = q.isEmpty() || c.name.toLowerCase().contains(q) || pretty.toLowerCase().contains(q)
                    || (c.image != null && c.image.toLowerCase().contains(q));
            if (!serverOk || !textOk) continue;
            n++;
            list.addView(card(list, c));
        }
        ((TextView) v(R.id.ct_count)).setText(n + " of " + Store.containers.size());
        v(R.id.ct_empty).setVisibility(n == 0 ? View.VISIBLE : View.GONE);
    }

    private View card(LinearLayout parent, final Models.ContainerItem c) {
        Object[] st = ContainerUi.statusOf(c.status, c.health, c.cpu, c.mem);
        int col = (Integer) st[1];
        boolean up = (Boolean) st[2];
        boolean hot = up && (c.cpu >= 85 || c.mem >= 90);
        int tile = Data.tileOf(c.name, c.image);
        View it = UI.inflate(parent, R.layout.item_container);
        UI.tint(it.findViewById(R.id.ct_tile), tile, 14);
        UI.icon((ImageView) it.findViewById(R.id.ct_icon), Data.iconOf(c.name, c.image), tile);
        ((TextView) it.findViewById(R.id.ct_name)).setText(Data.prettyName(c.name, c.image));
        String port = c.ports == null || c.ports.isEmpty() ? "" : " · " + shortPorts(c.ports);
        ((TextView) it.findViewById(R.id.ct_sub)).setText(c.name + " · " + c.serverName + port);
        UI.pill((TextView) it.findViewById(R.id.ct_status), (String) st[0], col);

        int cpu = (int) Math.round(c.cpu), ram = (int) Math.round(c.mem);
        ((TextView) it.findViewById(R.id.ct_cpu_pct)).setText(up ? cpu + "%" : "—");
        ((TextView) it.findViewById(R.id.ct_ram_pct)).setText(up ? ram + "%" : "—");
        View cf = it.findViewById(R.id.ct_cpu_fill), rf = it.findViewById(R.id.ct_ram_fill);
        cf.setBackground(UI.rect(hot && c.cpu >= 85 ? C.AMBER : C.CYAN, 0, 0, 3));
        rf.setBackground(UI.rect(hot && c.mem >= 90 ? C.RED : C.CYAN, 0, 0, 3));
        UI.fill(cf, up ? Math.min(1f, cpu / 100f) : 0f);
        UI.fill(rf, up ? Math.min(1f, ram / 100f) : 0f);

        boolean can = Session.canOperate() && !c.isProtected;
        ContainerUi.tintButton(it.findViewById(R.id.ct_start), C.GREEN, can && !up,
                () -> ContainerUi.act(this, c.serverId, c.name, "start", this::load));
        ContainerUi.tintButton(it.findViewById(R.id.ct_stop), C.RED, can && up, () -> ask(c, "stop"));
        ContainerUi.tintButton(it.findViewById(R.id.ct_restart), C.AMBER, can && up, () -> ask(c, "restart"));
        it.setOnClickListener(x -> nav().go("container", c.key()));
        return it;
    }

    /** "0.0.0.0:8888->80/tcp, :::8888->80/tcp" -> ":8888" */
    static String shortPorts(String ports) {
        StringBuilder sb = new StringBuilder();
        for (String p : ports.split(",")) {
            int arrow = p.indexOf("->");
            if (arrow < 0) continue;
            String host = p.substring(0, arrow);
            String hp = ":" + host.substring(host.lastIndexOf(':') + 1);
            if (sb.indexOf(hp) < 0) { if (sb.length() > 0) sb.append(' '); sb.append(hp); }
        }
        return sb.length() == 0 ? ports.split(",")[0].trim() : sb.toString();
    }

    private void ask(final Models.ContainerItem c, final String action) {
        ConfirmDialog.show(act(), Data.prettyName(c.name, c.image), c.serverName, c.name + " · " + c.image, action,
                () -> ContainerUi.act(this, c.serverId, c.name, action, this::load));
    }
}
