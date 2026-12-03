package com.example.netops;

import java.time.Duration;
import java.time.Instant;
import java.time.LocalDateTime;
import java.time.ZoneId;
import java.time.ZoneOffset;
import java.time.format.DateTimeFormatter;
import java.util.Locale;

/** Định dạng thời gian / dung lượng hiển thị trên app. Server trả giờ UTC dạng ISO-8601. */
public final class Fmt {
    private Fmt() {}

    private static final DateTimeFormatter HM = DateTimeFormatter.ofPattern("HH:mm", Locale.US);
    private static final DateTimeFormatter DAY = DateTimeFormatter.ofPattern("EEE d MMM", Locale.US);
    private static final DateTimeFormatter FULL = DateTimeFormatter.ofPattern("d MMM yyyy", Locale.US);

    public static Instant parse(String iso) {
        if (iso == null || iso.isEmpty()) return null;
        try { return Instant.parse(iso); } catch (Exception ignored) {}
        try { return LocalDateTime.parse(iso).toInstant(ZoneOffset.UTC); } catch (Exception ignored) {}
        return null;
    }

    /** "vừa xong", "5m", "3h", "2d" */
    public static String ago(String iso) {
        Instant t = parse(iso);
        if (t == null) return "—";
        long s = Math.max(0, Duration.between(t, Instant.now()).getSeconds());
        if (s < 45) return "now";
        if (s < 3600) return (s / 60) + "m";
        if (s < 86400) return (s / 3600) + "h";
        if (s < 86400 * 30) return (s / 86400) + "d";
        return (s / (86400 * 30)) + "mo";
    }

    /** Giờ địa phương "14:02" */
    public static String time(String iso) {
        Instant t = parse(iso);
        return t == null ? "—" : HM.format(t.atZone(ZoneId.systemDefault()));
    }

    /** "Today · 02:00", "Yesterday · 02:00", "Mon 12 Oct · 14:32" */
    public static String day(String iso) {
        Instant t = parse(iso);
        if (t == null) return "—";
        java.time.ZonedDateTime z = t.atZone(ZoneId.systemDefault());
        java.time.LocalDate today = java.time.LocalDate.now();
        String d = z.toLocalDate().equals(today) ? "Today"
                : z.toLocalDate().equals(today.minusDays(1)) ? "Yesterday" : DAY.format(z);
        return d + " · " + HM.format(z);
    }

    public static String date(String iso) {
        Instant t = parse(iso);
        return t == null ? "—" : FULL.format(t.atZone(ZoneId.systemDefault()));
    }

    /** Thời gian chạy: "6d 14h 22m" */
    public static String uptime(String startedIso) {
        Instant t = parse(startedIso);
        if (t == null) return "—";
        return span(Math.max(0, Duration.between(t, Instant.now()).getSeconds()));
    }

    public static String span(long s) {
        long d = s / 86400, h = (s % 86400) / 3600, m = (s % 3600) / 60;
        if (d > 0) return d + "d " + h + "h " + m + "m";
        if (h > 0) return h + "h " + m + "m";
        return m + "m " + (s % 60) + "s";
    }

    public static String bytes(long b) {
        if (b <= 0) return "—";
        String[] u = {"B", "KB", "MB", "GB", "TB"};
        double v = b; int i = 0;
        while (v >= 1024 && i < u.length - 1) { v /= 1024; i++; }
        return (v >= 100 || i == 0 ? String.format(Locale.US, "%.0f", v) : String.format(Locale.US, "%.1f", v)) + " " + u[i];
    }

    public static String pct(double v) { return Math.round(v) + "%"; }
}
