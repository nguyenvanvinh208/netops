package com.example.netops;

import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.TextView;

/** Hop thoai xac nhan Stop / Restart (lop phu toan man hinh). Bam Confirm moi goi API. */
public final class ConfirmDialog {
    private ConfirmDialog() {}

    /** Hop thoai xac nhan tu do (vd Restore database). icon: ten drawable ic_xxx. */
    public static void generic(final MainActivity act, String title, String body, String detail, String icon, final Runnable onConfirm) {
        final FrameLayout host = act.overlayHost();
        final View root = LayoutInflater.from(act).inflate(R.layout.view_confirm, host, false);
        I18n.apply(root);
        ((TextView) root.findViewById(R.id.cf_title)).setText(title);
        ((TextView) root.findViewById(R.id.cf_body)).setText(body);
        ((TextView) root.findViewById(R.id.cf_session)).setText(detail);
        UI.icon((ImageView) root.findViewById(R.id.cf_icon), icon, C.ON_RED);
        View card = root.findViewById(R.id.cf_card);
        ViewGroup.LayoutParams lp = card.getLayoutParams();
        lp.width = Math.min(UI.dp(318), act.getResources().getDisplayMetrics().widthPixels - UI.dp(72));
        card.setLayoutParams(lp);
        final Runnable close = () -> host.removeView(root);
        root.setOnClickListener(v -> close.run());
        root.findViewById(R.id.cf_cancel).setOnClickListener(v -> close.run());
        root.findViewById(R.id.cf_confirm).setOnClickListener(v -> { close.run(); if (onConfirm != null) onConfirm.run(); });
        host.addView(root);
    }

    /**
     * @param title   ten hien thi (vd "PostgreSQL")
     * @param server  ten server (vd "netops-server2")
     * @param detail  dong phu (vd "postgres · postgres:16")
     */
    public static void show(final MainActivity act, String title, String server, String detail, String action, final Runnable onConfirm) {
        final boolean restart = "restart".equals(action);
        final FrameLayout host = act.overlayHost();
        final View root = LayoutInflater.from(act).inflate(R.layout.view_confirm, host, false);
        I18n.apply(root);

        ((TextView) root.findViewById(R.id.cf_title)).setText(restart ? I18n.t("Restart ") + title + "?" : "Stop " + title + "?");
        ((TextView) root.findViewById(R.id.cf_body)).setText(restart
                ? I18n.t("This will stop and start the container on ") + server + I18n.t(". Active connections will drop for a few seconds.")
                : I18n.t("The container on ") + server + I18n.t(" will stop. Auto-healing will NOT restart it until you start it again."));
        ((TextView) root.findViewById(R.id.cf_session)).setText(detail);
        UI.icon((ImageView) root.findViewById(R.id.cf_icon), restart ? "restart" : "stop", C.ON_RED);

        View card = root.findViewById(R.id.cf_card);
        ViewGroup.LayoutParams lp = card.getLayoutParams();
        lp.width = Math.min(UI.dp(318), act.getResources().getDisplayMetrics().widthPixels - UI.dp(72));
        card.setLayoutParams(lp);

        final Runnable close = () -> host.removeView(root);
        root.setOnClickListener(v -> close.run());
        root.findViewById(R.id.cf_cancel).setOnClickListener(v -> close.run());
        root.findViewById(R.id.cf_confirm).setOnClickListener(v -> {
            close.run();
            if (onConfirm != null) onConfirm.run();
        });
        host.addView(root);
    }
}
