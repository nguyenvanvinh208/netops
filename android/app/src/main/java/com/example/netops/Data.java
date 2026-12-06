package com.example.netops;

/**
 * Hang so giao dien (moi truong, mau/icon theo loai container).
 * Du lieu that (server, container, alert, backup...) deu lay tu API - xem package net.
 */
public final class Data {
    private Data() {}

    // ---------------------------------------------------------------- moi truong
    public static final class Env {
        public final String name, tag, sub, servers, ping, icon;
        public final int tagColor, iconColor;
        Env(String name, String tag, int tagColor, String sub, String servers, String ping, String icon, int iconColor) {
            this.name = name; this.tag = tag; this.tagColor = tagColor; this.sub = sub; this.servers = servers;
            this.ping = ping; this.icon = icon; this.iconColor = iconColor;
        }
    }
    public static final Env[] ENVS = {
        new Env("Production", "PROD", C.RED, "Azure · Korea Central", "", "", "cloud", C.CYAN),
        new Env("Staging", "STAGE", C.AMBER, "Môi trường thử nghiệm · phát triển sau", "", "", "cloud", C.VIOLET),
        new Env("Development", "DEV", C.GREEN, "Môi trường lập trình · phát triển sau", "", "", "drive", C.GREEN)
    };
    /** Hiện NetOps chỉ quản lý Production; Staging / Development là hướng phát triển (hiển thị nhưng không chọn được). */
    public static boolean available(int env) { return env == 0; }

    // ---------------------------------------------------------------- container: mau + icon theo ten / image
    public static int tileOf(String name, String image) {
        String n = ((name == null ? "" : name) + " " + (image == null ? "" : image)).toLowerCase();
        if (n.contains("sql") && !n.contains("postgres")) return C.AMBER;
        if (n.contains("postgres")) return C.BLUE;
        if (n.contains("redis") || n.contains("mongo")) return C.PINK;
        if (n.contains("caddy") || n.contains("nginx")) return C.GREEN;
        return C.VIOLET;
    }

    public static String iconOf(String name, String image) {
        String n = ((name == null ? "" : name) + " " + (image == null ? "" : image)).toLowerCase();
        return n.contains("sql") || n.contains("postgres") || n.contains("redis") || n.contains("mongo") ? "db" : "box";
    }

    /** Ten than thien: "postgres" -> "PostgreSQL", "sql-server" -> "SQL Server"... con lai giu nguyen. */
    public static String prettyName(String name, String image) {
        String n = ((name == null ? "" : name) + " " + (image == null ? "" : image)).toLowerCase();
        if (n.contains("postgres")) return "PostgreSQL";
        if (n.contains("mssql") || n.contains("sql-server") || n.contains("sqlserver")) return "SQL Server";
        if (n.contains("web-api") || n.contains("netops-api") || n.contains("dotnet") || n.contains("aspnet")) return "C# Web API";
        return name;
    }
}
