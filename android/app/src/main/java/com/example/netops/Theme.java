package com.example.netops;

import android.content.Context;

import androidx.appcompat.app.AppCompatDelegate;

/** Chế độ sáng / tối của app. Lưu trên máy (SharedPreferences) để áp dụng ngay từ màn hình khởi động,
 *  trước cả khi đăng nhập. Màu lấy từ res/values (sáng) và res/values-night (tối). */
public final class Theme {
    private Theme() {}
    private static final String PREF = "netops_ui", KEY = "dark";

    public static boolean isDark(Context c) {
        return c.getSharedPreferences(PREF, Context.MODE_PRIVATE).getBoolean(KEY, true);   // mặc định: tối (như thiết kế gốc)
    }

    /** Gọi trước super.onCreate() của Activity. */
    public static void applySaved(Context c) {
        Store.darkMode = isDark(c);
        AppCompatDelegate.setDefaultNightMode(Store.darkMode ? AppCompatDelegate.MODE_NIGHT_YES : AppCompatDelegate.MODE_NIGHT_NO);
    }

    /** Đổi chế độ: lưu lại rồi AppCompat tự dựng lại Activity (màn hình hiện tại được giữ nhờ Nav). */
    public static void set(Context c, boolean dark) {
        Store.darkMode = dark;
        c.getSharedPreferences(PREF, Context.MODE_PRIVATE).edit().putBoolean(KEY, dark).apply();
        AppCompatDelegate.setDefaultNightMode(dark ? AppCompatDelegate.MODE_NIGHT_YES : AppCompatDelegate.MODE_NIGHT_NO);
    }
}
