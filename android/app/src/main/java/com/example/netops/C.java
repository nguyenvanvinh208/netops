package com.example.netops;

import android.content.Context;

import androidx.core.content.ContextCompat;

/** Bảng màu dùng trong code Java. Giá trị nạp từ res/values/colors.xml (sáng) hoặc
 *  res/values-night/colors.xml (tối) mỗi khi Activity được tạo – xem {@link #load(Context)}.
 *  Giá trị khởi tạo dưới đây là bản tối, dùng khi chưa nạp (vd dịch vụ nền). */
public final class C {
    private C() {}
    public static int BG = 0xFF0A0F1F;
    public static int CARD = 0xFF121A30;
    public static int FIELD = 0xFF1A2444;
    public static int NAV = 0xFF0C1326;
    public static int STROKE = 0xFF27335C;
    public static int TEXT = 0xFFEAF0FF;
    public static int MUTED = 0xFF8B98BD;
    public static int DIM = 0xFF5C6891;
    public static int CYAN = 0xFF22D3EE;
    public static int BLUE = 0xFF4C8DFF;
    public static int VIOLET = 0xFF8B7CFF;
    public static int GREEN = 0xFF34D399;
    public static int RED = 0xFFFB4F6D;
    public static int AMBER = 0xFFFBBF24;
    public static int AMBER2 = 0xFFFABF33;
    public static int ON_CYAN = 0xFF04122A;
    public static int ON_RED = 0xFF2A0610;
    public static int PANEL = 0xFF070B18;
    public static int PINK = 0xFFFA5C8C;
    public static int INK = 0xFF0A0F1F;

    /** Nạp lại bảng màu theo chế độ sáng/tối hiện tại của Context (gọi sau super.onCreate của Activity). */
    public static void load(Context c) {
        BG = ContextCompat.getColor(c, R.color.bg);
        CARD = ContextCompat.getColor(c, R.color.card);
        FIELD = ContextCompat.getColor(c, R.color.field);
        NAV = ContextCompat.getColor(c, R.color.nav);
        STROKE = ContextCompat.getColor(c, R.color.stroke);
        TEXT = ContextCompat.getColor(c, R.color.text);
        MUTED = ContextCompat.getColor(c, R.color.muted);
        DIM = ContextCompat.getColor(c, R.color.dim);
        CYAN = ContextCompat.getColor(c, R.color.cyan);
        BLUE = ContextCompat.getColor(c, R.color.blue);
        VIOLET = ContextCompat.getColor(c, R.color.violet);
        GREEN = ContextCompat.getColor(c, R.color.green);
        RED = ContextCompat.getColor(c, R.color.red);
        AMBER = ContextCompat.getColor(c, R.color.amber);
        AMBER2 = ContextCompat.getColor(c, R.color.amber2);
        ON_CYAN = ContextCompat.getColor(c, R.color.on_cyan);
        ON_RED = ContextCompat.getColor(c, R.color.on_red);
        PANEL = ContextCompat.getColor(c, R.color.panel);
        PINK = ContextCompat.getColor(c, R.color.pink);
        INK = ContextCompat.getColor(c, R.color.ink);
    }
}
