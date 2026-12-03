package com.example.netops.net;

import android.os.Handler;
import android.os.Looper;

import com.google.gson.Gson;
import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.atomic.AtomicInteger;

import okhttp3.Request;
import okhttp3.Response;
import okhttp3.WebSocket;
import okhttp3.WebSocketListener;

/**
 * Client SignalR tối giản (giao thức JSON qua WebSocket, không cần thêm thư viện).
 * - Nhận sự kiện server đẩy xuống: "metrics", "alert", "healing", "backup", "container", "log".
 * - Gọi hàm trên hub: StartLogs, StopLogs, RunCommand.
 * - Tự kết nối lại (2s, 4s, 8s... tối đa 30s) và tự refresh JWT khi hết hạn.
 * Mọi callback chạy trên main thread nên Fragment dùng trực tiếp được.
 */
public final class Realtime {
    public interface Listener { void on(JsonElement payload); }
    public interface Result { void done(JsonElement result, String error); }
    public interface StateListener { void changed(boolean connected); }

    private static final String RS = "\u001e";   // ký tự kết thúc mỗi message SignalR
    private static final Realtime INSTANCE = new Realtime();
    public static Realtime get() { return INSTANCE; }

    private final Handler main = new Handler(Looper.getMainLooper());
    private final Gson gson = new Gson();
    private final Map<String, CopyOnWriteArrayList<Listener>> listeners = new HashMap<>();
    private final CopyOnWriteArrayList<StateListener> stateListeners = new CopyOnWriteArrayList<>();
    private final Map<String, Result> pending = new HashMap<>();
    private final AtomicInteger ids = new AtomicInteger();
    private WebSocket ws;
    private volatile boolean connected, wanted;
    private int retry;

    private Realtime() {}

    public boolean isConnected() { return connected; }

    // ------------------------------------------------------------------ đăng ký sự kiện
    public synchronized void on(String event, Listener l) {
        CopyOnWriteArrayList<Listener> list = listeners.get(event);
        if (list == null) { list = new CopyOnWriteArrayList<>(); listeners.put(event, list); }
        list.add(l);
    }

    public synchronized void off(String event, Listener l) {
        List<Listener> list = listeners.get(event);
        if (list != null) list.remove(l);
    }

    public void onState(StateListener l) { stateListeners.add(l); }
    public void offState(StateListener l) { stateListeners.remove(l); }

    // ------------------------------------------------------------------ kết nối
    public synchronized void start() {
        wanted = true;
        if (ws != null) return;
        open();
    }

    public synchronized void stop() {
        wanted = false;
        if (ws != null) { ws.close(1000, "bye"); ws = null; }
        setConnected(false);
    }

    private synchronized void open() {
        String token = Session.token;
        if (!wanted || token == null) return;
        String url = ApiClient.BASE_URL.replaceFirst("^http", "ws") + "hubs/netops?access_token=" + token;
        Request req = new Request.Builder().url(url).build();
        ws = ApiClient.wsClient().newWebSocket(req, new WebSocketListener() {
            @Override public void onOpen(WebSocket socket, Response response) {
                socket.send("{\"protocol\":\"json\",\"version\":1}" + RS);
            }

            @Override public void onMessage(WebSocket socket, String text) {
                for (String part : text.split(RS)) if (!part.trim().isEmpty()) handle(socket, part);
            }

            @Override public void onClosed(WebSocket socket, int code, String reason) { dropped(socket, false); }

            @Override public void onFailure(WebSocket socket, Throwable t, Response response) {
                dropped(socket, response != null && response.code() == 401);
            }
        });
    }

    private void handle(WebSocket socket, String json) {
        JsonObject m;
        try { m = JsonParser.parseString(json).getAsJsonObject(); } catch (Exception e) { return; }
        if (!m.has("type")) {                                  // phản hồi handshake: {} hoặc {"error":...}
            if (m.has("error")) { socket.close(1000, "handshake"); return; }
            retry = 0;
            setConnected(true);
            schedulePing(socket);
            return;
        }
        int type = m.get("type").getAsInt();
        if (type == 1) {                                       // server gọi sự kiện
            String target = m.get("target").getAsString();
            JsonArray args = m.has("arguments") ? m.getAsJsonArray("arguments") : new JsonArray();
            final JsonElement payload = args.size() > 0 ? args.get(0) : null;
            List<Listener> list;
            synchronized (this) { list = listeners.get(target); }
            if (list != null) for (final Listener l : list) main.post(() -> l.on(payload));
        } else if (type == 3) {                                // kết quả của invoke
            String id = m.has("invocationId") ? m.get("invocationId").getAsString() : null;
            final Result r;
            synchronized (pending) { r = id == null ? null : pending.remove(id); }
            if (r != null) {
                final JsonElement res = m.has("result") ? m.get("result") : null;
                final String err = m.has("error") ? m.get("error").getAsString() : null;
                main.post(() -> r.done(res, err));
            }
        } else if (type == 7) {                                // server đóng
            socket.close(1000, "closed by server");
        }
    }

    private void schedulePing(final WebSocket socket) {
        main.postDelayed(new Runnable() {
            @Override public void run() {
                if (socket != ws || !connected) return;
                socket.send("{\"type\":6}" + RS);
                main.postDelayed(this, 15_000);
            }
        }, 15_000);
    }

    private void dropped(WebSocket socket, final boolean unauthorized) {
        synchronized (this) {
            if (socket != ws) return;
            ws = null;
        }
        setConnected(false);
        failPending();
        if (!wanted) return;
        final long delay = Math.min(30_000, 2_000L << Math.min(retry++, 4));
        new Thread(() -> {
            try {
                if (unauthorized) ApiClient.refreshNow();      // JWT hết hạn -> đổi JWT mới rồi nối lại
                Thread.sleep(delay);
            } catch (Exception ignored) {}
            synchronized (Realtime.this) { if (wanted && ws == null) open(); }
        }).start();
    }

    private void failPending() {
        final List<Result> list;
        synchronized (pending) { list = new ArrayList<>(pending.values()); pending.clear(); }
        for (final Result r : list) main.post(() -> r.done(null, "disconnected"));
    }

    private void setConnected(final boolean c) {
        if (connected == c) return;
        connected = c;
        for (final StateListener l : stateListeners) main.post(() -> l.changed(c));
    }

    // ------------------------------------------------------------------ gọi hàm trên hub
    public void invoke(String target, Result cb, Object... args) {
        WebSocket s = ws;
        if (s == null || !connected) { if (cb != null) main.post(() -> cb.done(null, "not connected")); return; }
        JsonObject m = new JsonObject();
        m.addProperty("type", 1);
        String id = String.valueOf(ids.incrementAndGet());
        if (cb != null) {
            m.addProperty("invocationId", id);
            synchronized (pending) { pending.put(id, cb); }
        }
        m.addProperty("target", target);
        m.add("arguments", gson.toJsonTree(args));
        s.send(gson.toJson(m) + RS);
    }

    /** Đổi JSON payload sang lớp Java (Models...). */
    public <T> T parse(JsonElement e, Class<T> cls) {
        try { return e == null ? null : gson.fromJson(e, cls); } catch (Exception ex) { return null; }
    }
}
