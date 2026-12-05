package com.example.netops;

import android.view.View;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;

/** Lich su Auto-healing that (GET api/Healing): moi lan he thong tu start/restart container, ket qua, thoi gian phuc hoi. */
public class HealingFragment extends BaseFragment {
    @Override protected int layout() { return R.layout.fragment_healing; }

    @Override protected void init() {
        ((RingView) v(R.id.hl_ring)).setProgress(0f);
        load();
        listen("healing", p -> load());
    }

    private void load() {
        Net.call(this, ApiClient.get().healing(50), (Models.HealingResp r) -> { if (r != null) render(r); });
    }

    private void render(Models.HealingResp r) {
        ((TextView) v(R.id.hdr_sub)).setText(r.enabled ? I18n.t("Automatic recovery log · ") + r.total + " total" : I18n.t("Auto-healing is disabled on server"));
        ((TextView) v(R.id.hl_count)).setText(String.valueOf(r.today));
        int rate = (int) Math.round(r.successRate);
        int col = rate >= 90 ? C.GREEN : rate >= 60 ? C.AMBER : C.RED;
        UI.pill((TextView) v(R.id.hl_rate), rate + I18n.t("% SUCCESS"), col);
        ((RingView) v(R.id.hl_ring)).setProgress(r.today == 0 ? 1f : rate / 100f);

        LinearLayout list = v(R.id.hl_list);
        list.removeAllViews();
        if (r.items == null || r.items.isEmpty()) {
            View it = UI.inflate(list, R.layout.item_heal);
            UI.tint(it.findViewById(R.id.hl_tile), C.GREEN, 12);
            UI.icon((ImageView) it.findViewById(R.id.hl_icon), "check", C.GREEN);
            ((TextView) it.findViewById(R.id.hl_title)).setText(I18n.t("Nothing to heal yet"));
            ((TextView) it.findViewById(R.id.hl_desc)).setText(I18n.t("Containers crashing or failing health checks will be restarted automatically."));
            ((TextView) it.findViewById(R.id.hl_time)).setText("");
            list.addView(it);
            return;
        }
        for (Models.HealEvent e : r.items) {
            boolean ok = "Success".equals(e.result), gaveUp = "GaveUp".equals(e.result);
            int c = ok ? C.CYAN : gaveUp ? C.RED : C.AMBER;
            String icon = gaveUp ? "warn" : "start".equals(e.action) ? "play" : "restart";
            String title = gaveUp ? "Auto-heal stopped" : ok ? ("start".equals(e.action) ? "Container started" : "Container restarted")
                    : I18n.t("Restart failed (attempt ") + e.attempt + ")";
            View it = UI.inflate(list, R.layout.item_heal);
            UI.tint(it.findViewById(R.id.hl_tile), c, 12);
            UI.icon((ImageView) it.findViewById(R.id.hl_icon), icon, c);
            ((TextView) it.findViewById(R.id.hl_title)).setText(title);
            ((TextView) it.findViewById(R.id.hl_desc)).setText(e.message);
            String when = Fmt.time(e.createdAt) + " · " + e.serverName;
            if (ok) when += I18n.t(" · recovered in ") + Math.round(e.durationSeconds) + "s";
            ((TextView) it.findViewById(R.id.hl_time)).setText(when);
            final String target = e.serverId + "/" + e.container;
            it.setOnClickListener(x -> nav().go("container", target));
            list.addView(it);
        }
    }
}
