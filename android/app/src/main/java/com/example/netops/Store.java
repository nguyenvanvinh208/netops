package com.example.netops;

import com.example.netops.net.Models;

import java.util.ArrayList;
import java.util.List;

/** Trang thai dung chung toan app (lua chon tren man hinh + du lieu tai tu API de dung lai giua cac man). */
public final class Store {
    private Store() {}

    public static int env = 0;          // 0 Production, 1 Staging, 2 Development
    /** Màn cần mở sau khi đăng nhập xong (bấm vào thông báo khi app chưa chạy), vd "alertdetail" + id. */
    public static volatile String pendingOpen, pendingArg;
    public static int dashServer = 0;   // 0 All, 1 Server 1, 2 Server 2
    public static int perfRange = 1;    // 0 1H, 1 24H, 2 7D, 3 30D
    public static int contServer = 0;   // 0 All, 1..n server
    public static int dbSel = 0;        // index trong Store.dbs
    public static int avatar = 0;
    public static int poll = 1;         // index trong POLL_SECONDS
    public static boolean autoHeal = true;
    public static boolean notif = true;
    public static boolean darkMode = true;
    public static boolean faceId = true;

    public static final int[] POLL_SECONDS = {5, 15, 30, 60};
    public static final String[] ENV_NAMES = {"Production Azure", "Staging AWS", "Development Local"};

    // ----- du lieu lay tu API, giu lai de man khac dung ngay khong phai cho -----
    public static List<Models.DbInfo> dbs = new ArrayList<>();
    public static Models.ImagesResp images;
    public static List<Models.ContainerItem> containers = new ArrayList<>();

    public static long pollMs() { return POLL_SECONDS[Math.max(0, Math.min(poll, POLL_SECONDS.length - 1))] * 1000L; }

    public static int pollIndex(int seconds) {
        for (int i = 0; i < POLL_SECONDS.length; i++) if (POLL_SECONDS[i] >= seconds) return i;
        return POLL_SECONDS.length - 1;
    }

    public interface Toaster { void show(String msg); }
    public static Toaster toaster;
    public static void say(String msg) { if (toaster != null) toaster.show(msg); }

    public static Models.ContainerItem findContainer(int serverId, String name) {
        for (Models.ContainerItem c : containers) if (c.serverId == serverId && c.name.equals(name)) return c;
        return null;
    }
}
