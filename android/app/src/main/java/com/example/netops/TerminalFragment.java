package com.example.netops;

import android.view.KeyEvent;
import android.view.inputmethod.EditorInfo;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Realtime;
import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;

/**
 * Terminal: log that cua container chay truc tiep (SignalR "docker logs -f") + lenh trong danh sach cho phep
 * (docker ps, docker stats, logs 100, uptime, df -h...). Khong phai shell tu do -> an toan.
 * arg = "serverId/name".
 */
public class TerminalFragment extends BaseFragment {
    private static final int MAX_LINES = 400;
    private int serverId = 1;
    private String name = "";
    private LinearLayout lines;
    private ScrollView scroll;
    private EditText input;
    private String last = "";
    private boolean streaming;

    @Override protected int layout() { return R.layout.fragment_terminal; }

    @Override protected void init() {
        Object[] p = ContainerDetailFragment.parseArg(arg());
        serverId = (Integer) p[0];
        name = (String) p[1];
        Models.ContainerItem c = Store.findContainer(serverId, name);
        String srv = c != null ? c.serverName : "server" + serverId;
        ((TextView) v(R.id.hdr_title)).setText(name);
        ((TextView) v(R.id.tm_path)).setText("  " + srv + ":~/" + name);
        lines = v(R.id.tm_lines);
        scroll = v(R.id.tm_scroll);
        input = v(R.id.tm_et);
        status(false);

        add("$ docker logs -f " + name, C.CYAN);
        // 1) 50 dòng gần nhất qua REST cho nhanh, 2) sau đó nối luồng realtime
        Net.call(this, ApiClient.get().logs(serverId, name, 50), (Models.Logs r) -> {
            if (r != null && r.lines != null) for (String l : r.lines) addLog(l);
            startStream();
        }, (code, msg) -> { add("[netops] " + msg, C.RED); startStream(); });

        listen("log", payload -> {
            if (payload == null || !payload.isJsonObject()) return;
            JsonObject o = payload.getAsJsonObject();
            if (!o.has("name") || !name.equals(o.get("name").getAsString())) return;
            String line = o.has("line") && !o.get("line").isJsonNull() ? o.get("line").getAsString() : "";
            if (o.has("end")) { streaming = false; status(false); add(line, C.MUTED); return; }
            addLog(line);
        });
        Realtime.StateListener sl = connected -> { if (connected && !streaming) startStream(); if (!connected) { streaming = false; status(false); } };
        Realtime.get().onState(sl);
        stateListener = sl;

        input.setOnEditorActionListener((tv, actionId, ev) -> {
            if (actionId == EditorInfo.IME_ACTION_SEND || actionId == EditorInfo.IME_ACTION_DONE
                    || (ev != null && ev.getKeyCode() == KeyEvent.KEYCODE_ENTER)) { run(input.getText().toString().trim()); return true; }
            return false;
        });
        tap(R.id.key_esc, () -> setInput(""));
        tap(R.id.key_ctrl, () -> { if (streaming) stopStream(); else startStream(); });
        tap(R.id.key_tab, () -> {
            String in = input.getText().toString();
            for (String cmd : new String[]{"docker ps", "docker stats", "docker top", "docker inspect", "logs 100", "uptime", "df -h", "free -m"})
                if (!in.isEmpty() && cmd.startsWith(in)) { setInput(cmd); return; }
        });
        tap(R.id.key_up, () -> { if (!last.isEmpty()) setInput(last); });
        tap(R.id.key_down, () -> setInput(""));
        tap(R.id.key_left, () -> { String in = input.getText().toString(); if (!in.isEmpty()) setInput(in.substring(0, in.length() - 1)); });
        tap(R.id.key_right, () -> run(input.getText().toString().trim()));
    }

    private Realtime.StateListener stateListener;

    @Override public void onDestroyView() {
        stopStream();
        if (stateListener != null) Realtime.get().offState(stateListener);
        super.onDestroyView();
    }

    private void startStream() {
        if (!isAdded()) return;
        if (!Realtime.get().isConnected()) { Realtime.get().start(); status(false); return; }
        Realtime.get().invoke("StartLogs", (res, err) -> {
            streaming = err == null && res != null && res.getAsBoolean();
            status(streaming);
            if (err != null) add("[netops] realtime: " + err, C.AMBER);
        }, serverId, name, 0);
    }

    private void stopStream() {
        if (streaming && Realtime.get().isConnected()) Realtime.get().invoke("StopLogs", null);
        streaming = false;
        if (isAdded()) status(false);
    }

    private void status(boolean live) {
        ((TextView) v(R.id.hdr_sub)).setText(live ? I18n.t("SSH · streaming logs") : Realtime.get().isConnected() ? I18n.t("SSH · paused (CTRL to resume)") : "connecting…");
        TextView chip = v(R.id.tm_live);
        if (chip != null) {
            chip.setText(live ? "● LIVE" : "● PAUSED");
            chip.setTextColor(live ? C.GREEN : C.AMBER);
        }
    }

    private void setInput(String s) { input.setText(s); input.setSelection(s.length()); }

    private void addLog(String l) {
        String u = l.toUpperCase();
        int col = u.contains("ERROR") || u.contains("FATAL") || u.contains("EXCEPTION") || u.contains("FAIL") ? C.RED
                : u.contains("WARN") ? C.AMBER : C.TEXT;
        // bỏ phần thời gian dài của docker (2026-12-03T07:05:02.123456789Z) cho gọn
        if (l.length() >= 20 && l.charAt(4) == '-' && l.charAt(10) == 'T') {
            int sp = l.indexOf(' ');
            if (sp > 0) l = "[" + Fmt.time(l.substring(0, sp)) + "] " + l.substring(sp + 1);
            else l = "";            // dòng trống của chương trình (docker chỉ gửi mỗi mốc thời gian) -> in dòng trống
        }
        add(l, col);
    }

    private void add(String text, int color) {
        if (lines.getChildCount() >= MAX_LINES) lines.removeViewAt(0);
        TextView t = (TextView) UI.inflate(lines, R.layout.item_term_line);
        t.setText(text.replace("  ", "  "));
        t.setTextColor(color);
        lines.addView(t);
        scroll.post(() -> scroll.smoothScrollTo(0, scroll.getChildAt(0).getHeight()));
    }

    private void run(String cmd) {
        setInput("");
        if (cmd.isEmpty()) return;
        add("$ " + cmd, C.CYAN);
        last = cmd;
        if (cmd.equals("clear")) { lines.removeAllViews(); return; }
        if (!Realtime.get().isConnected()) {
            // không có realtime: chỉ hỗ trợ "logs n" qua REST
            if (cmd.startsWith("logs")) {
                int n = 50;
                try { n = Integer.parseInt(cmd.substring(4).trim()); } catch (Exception ignored) {}
                Net.call(this, ApiClient.get().logs(serverId, name, n), (Models.Logs r) -> {
                    if (r != null && r.lines != null) for (String l : r.lines) addLog(l);
                });
            } else add(I18n.t("[netops] realtime chưa kết nối, thử lại sau vài giây"), C.AMBER);
            return;
        }
        Realtime.get().invoke("RunCommand", (res, err) -> {
            if (!isAdded()) return;
            if (err != null) { add("[netops] " + err, C.RED); return; }
            if (res != null && res.isJsonArray()) {
                JsonArray arr = res.getAsJsonArray();
                for (JsonElement e : arr) add(e.isJsonNull() ? "" : e.getAsString(), C.TEXT);
            }
        }, serverId, name, cmd);
    }
}
