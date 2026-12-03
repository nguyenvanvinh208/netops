package com.example.netops;

import android.view.View;
import android.view.ViewGroup;
import android.widget.ImageView;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.AuthModels;

/** Phan dung chung cho man Containers va Container detail. */
final class ContainerUi {
    private ContainerUi() {}

    /** Nut vien mau (Start/Stop/Restart): mo di khi bi vo hieu. */
    static void tintButton(View btn, int color, boolean enabled, final Runnable onClick) {
        float a = enabled ? 1f : 0.35f;
        ViewGroup g = (ViewGroup) btn;
        float r = btn.getLayoutParams().height >= UI.dp(46) ? 14 : 12;
        btn.setBackground(UI.rect(UI.alpha(color, 0.12f * a), UI.alpha(color, 0.5f * a), 1, r));
        UI.iconTint((ImageView) g.getChildAt(0), UI.alpha(color, a));
        ((TextView) g.getChildAt(1)).setTextColor(UI.alpha(color, a));
        btn.setOnClickListener(enabled ? (View.OnClickListener) x -> onClick.run() : null);
        btn.setClickable(enabled);
    }

    /** {nhan, mau, dang chay?} tu du lieu that. */
    static Object[] statusOf(String status, String health, double cpu, double mem) {
        boolean up = "Running".equalsIgnoreCase(status);
        if (!up) return new Object[]{"Stopped", C.MUTED, false};
        if ("unhealthy".equalsIgnoreCase(health)) return new Object[]{"Unhealthy", C.RED, true};
        if (cpu >= 85 || mem >= 90) return new Object[]{"Slow", C.AMBER, true};
        return new Object[]{"Running", C.GREEN, true};
    }

    /** Goi API start/stop/restart, bao ket qua, roi chay after (tai lai danh sach). */
    static void act(final BaseFragment f, int serverId, final String name, final String action, final Runnable after) {
        String verb = "stop".equals(action) ? "Stopping " : "start".equals(action) ? "Starting " : "Restarting ";
        Store.say(verb + name + "…");
        Net.call(f, ApiClient.get().containerAction(serverId, name, action), (AuthModels.Msg m) -> {
            Store.say(m != null && m.message != null ? m.message : name + " " + action + " ok");
            if (after != null) after.run();
        });
    }
}
