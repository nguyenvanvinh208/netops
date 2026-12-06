package com.example.netops;

import android.view.View;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Session;

import retrofit2.Call;
import retrofit2.Callback;
import retrofit2.Response;

/**
 * Chọn môi trường. Hiện NetOps chỉ quản lý Production (số liệu đo thật: server online + độ trễ API).
 * Staging / Development hiển thị mờ, không chọn được: hướng phát triển sau.
 */
public class EnvFragment extends BaseFragment {
    private String prodServers = "…", prodPing = "";
    private boolean prodOk = true;

    @Override protected int layout() { return R.layout.fragment_env; }

    @Override protected void init() {
        Store.env = 0;                                   // chỉ Production dùng được
        render();
        tap(R.id.env_connect, () -> nav().go("connecting"));
        measure();
    }

    /** Đo thật: gọi overview, đếm server online và thời gian phản hồi. */
    private void measure() {
        if (Session.token == null) { prodServers = "—"; render(); return; }
        final long t0 = System.currentTimeMillis();
        ApiClient.get().overview(Session.bearer()).enqueue(new Callback<Models.Overview>() {
            @Override public void onResponse(Call<Models.Overview> c, Response<Models.Overview> r) {
                if (!isAdded()) return;
                long ms = System.currentTimeMillis() - t0;
                if (r.isSuccessful() && r.body() != null && r.body().servers != null) {
                    int up = 0;
                    for (Models.ServerDto s : r.body().servers) if (DashboardFragment.isUp(s)) up++;
                    prodServers = up + " / " + r.body().servers.size() + I18n.t(" servers online");
                    prodOk = up == r.body().servers.size();
                    prodPing = ms + " ms";
                } else { prodServers = I18n.t("Không đọc được trạng thái"); prodOk = false; prodPing = ""; }
                render();
            }
            @Override public void onFailure(Call<Models.Overview> c, Throwable t) {
                if (!isAdded()) return;
                prodServers = I18n.t("Không kết nối được máy chủ"); prodOk = false; prodPing = "";
                render();
            }
        });
    }

    private void render() {
        LinearLayout list = v(R.id.env_list);
        list.removeAllViews();
        for (int i = 0; i < Data.ENVS.length; i++) {
            final int idx = i;
            final boolean live = Data.available(i);
            Data.Env e = Data.ENVS[i];
            boolean sel = Store.env == i;
            View it = UI.inflate(list, R.layout.item_env);
            UI.tint(it.findViewById(R.id.env_tile), e.iconColor, 16);
            UI.icon((ImageView) it.findViewById(R.id.env_icon), e.icon, e.iconColor);
            ((TextView) it.findViewById(R.id.env_name)).setText(e.name);
            UI.pill((TextView) it.findViewById(R.id.env_tag), e.tag, e.tagColor);
            ((TextView) it.findViewById(R.id.env_sub)).setText(I18n.t(e.sub));

            TextView servers = it.findViewById(R.id.env_servers);
            TextView ping = it.findViewById(R.id.env_ping);
            View dot = it.findViewById(R.id.env_dot), sep = it.findViewById(R.id.env_sep);
            if (live) {
                servers.setText(prodServers);
                ping.setText(prodPing);
                sep.setVisibility(prodPing.isEmpty() ? View.GONE : View.VISIBLE);
                dot.setBackground(UI.oval(prodOk ? C.GREEN : C.AMBER, 0, 0));
            } else {
                servers.setText(I18n.t("Sắp ra mắt"));
                servers.setTextColor(C.MUTED);
                ping.setText("");
                sep.setVisibility(View.GONE);
                dot.setBackground(UI.oval(C.DIM, 0, 0));
            }

            it.setBackground(UI.rect(sel ? C.FIELD : C.CARD, sel ? C.CYAN : C.STROKE, sel ? 1.5f : 1, 22));
            if (sel) UI.glow(it, UI.alpha(C.CYAN, 0.4f), 12, 22); else UI.noGlow(it);
            View chk = it.findViewById(R.id.env_check);
            chk.setBackground(sel ? UI.grad(0, true, true) : UI.oval(0, C.DIM, 1.5f));
            it.findViewById(R.id.env_check_icon).setVisibility(sel ? View.VISIBLE : View.GONE);
            if (!live) {
                it.setAlpha(0.5f);
                chk.setVisibility(View.INVISIBLE);
                it.setOnClickListener(x -> Store.say(I18n.t("Hiện NetOps chỉ quản lý Production · môi trường này sẽ phát triển sau")));
            } else it.setOnClickListener(x -> { Store.env = idx; render(); });
            list.addView(it);
        }
    }
}
