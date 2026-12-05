package com.example.netops;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

import com.example.netops.net.Session;

/** Bật máy / cập nhật app xong -> bật lại dịch vụ nhận cảnh báo (nếu người dùng đã bật và có phiên đăng nhập được nhớ). */
public class BootReceiver extends BroadcastReceiver {
    @Override public void onReceive(Context context, Intent intent) {
        String a = intent.getAction();
        if (!Intent.ACTION_BOOT_COMPLETED.equals(a) && !Intent.ACTION_MY_PACKAGE_REPLACED.equals(a)) return;
        Session.init(context);
        if (Session.hasSaved() && AlertService.enabled(context)) AlertService.start(context);
    }
}
