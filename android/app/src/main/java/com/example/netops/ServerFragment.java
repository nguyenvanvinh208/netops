package com.example.netops;

import android.view.View;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.example.netops.net.ApiClient;
import com.example.netops.net.Models;
import com.example.netops.net.Realtime;
import com.example.netops.net.Session;

/** Server detail: tai nguyen hien tai (realtime), bieu do CPU vs RAM that theo 1H/24H/7D/30D, container tren server. */
public class ServerFragment extends BaseFragment {
    private static final String[] RANGES = {"1h", "24h", "7d", "30d"};
    private int srv = 1;
    private boolean warned;

    @Override protected int layout() { return R.layout.fragment_server; }

    @Override protected void init() {
        try { srv = Integer.parseInt(arg()); } catch (Exception e) { srv = 1; }
        current();
        range();
        listen("metrics", payload -> {
            Models.Overview o = Realtime.get().parse(payload, Models.Overview.class);
            if (o == null) return;
            Session.overview = o;
            current();
        });
        every(30_000, this::loadMetrics);   // biểu đồ: server lưu 1 mẫu/phút, hỏi 30 giây/lần để trễ tối đa ~1,5 phút
    }

    private Models.ServerDto sd() {
        if (Session.overview != null && Session.overview.servers != null)
            for (Models.ServerDto x : Session.overview.servers) if (x.id == srv) return x;
        return null;
    }

    private void current() {
        Models.ServerDto sd = sd();
        ((TextView) v(R.id.hdr_title)).setText(sd != null ? sd.name : "Server " + srv);
        ((TextView) v(R.id.hdr_sub)).setText(sd != null ? sd.ipAddress + " · up " + Fmt.span(sd.uptime) : "loading…");
        boolean up = sd != null && DashboardFragment.isUp(sd);
        UI.pill((TextView) v(R.id.sr_chip), sd == null ? "—" : up ? "Online" : "Offline", sd == null ? C.MUTED : up ? C.GREEN : C.RED);

        int[] vals = sd != null ? new int[]{(int) Math.round(sd.cpu), (int) Math.round(sd.ram), (int) Math.round(sd.disk)} : new int[]{0, 0, 0};
        int[] cols = {C.CYAN, C.VIOLET, C.BLUE};
        int[] vi = {R.id.rs_0_v, R.id.rs_1_v, R.id.rs_2_v}, fi = {R.id.rs_0_f, R.id.rs_1_f, R.id.rs_2_f};
        for (int k = 0; k < 3; k++) {
            ((TextView) v(vi[k])).setText(up ? vals[k] + "%" : "—");
            View f = v(fi[k]);
            f.setBackground(UI.rect(cols[k], 0, 0, 2));
            UI.fill(f, up ? vals[k] / 100f : 0f);
        }
        containers();
    }

    private void range() {
        UI.chips((LinearLayout) v(R.id.chips_perf), new String[]{"1H", "24H", "7D", "30D"}, Store.perfRange, true, 12,
                i -> { Store.perfRange = i; range(); });
        loadMetrics();
    }

    private void loadMetrics() {
        final int r = Store.perfRange;
        Net.call(this, ApiClient.get().metrics(srv, RANGES[r]), (Models.Metrics m) -> {
            if (m == null || r != Store.perfRange) return;
            PerfChartView ch = v(R.id.pf_chart);
            if (m.cpuPts != null) {                                                  // backend mới: có chỗ trống thật
                ch.setSeries(m.cpuPts, m.cpuMaxPts, m.ramPts);
                ch.setTimeline(m.fromMs, m.stepMs, r == 0 ? "HH:mm" : r == 1 ? "HH:mm" : "HH:mm d/M");
            }
            else ch.setPercent(m.cpu, m.ram);                                       // backend cũ
            int[] l = {R.id.pf_l0, R.id.pf_l1, R.id.pf_l2, R.id.pf_l3, R.id.pf_l4};
            String[] lb = localLabels(r);                 // nhãn giờ theo giờ của điện thoại (server tính theo UTC)
            for (int i = 0; i < 5; i++)
                ((TextView) v(l[i])).setText(lb != null ? lb[i] : m.labels != null && i < m.labels.size() ? m.labels.get(i) : "");
            ((TextView) v(R.id.pf_peak_note)).setText(peakNote(m));
            hotList(m);
            ((TextView) v(R.id.mt_0)).setText(m.hasData ? Fmt.pct(m.cpuAvg) : "—");
            ((TextView) v(R.id.mt_1)).setText(m.hasData ? Fmt.pct(m.cpuPeak) : "—");
            ((TextView) v(R.id.mt_2)).setText(m.hasData ? Fmt.pct(m.cpuMin) : "—");
            if (!m.hasData && !warned) warned = true; else if (!m.hasData) return;
            if (!m.hasData) Store.say(I18n.t("Chưa có dữ liệu lịch sử cho khoảng này (mẫu được lưu mỗi phút)"));
        });
    }

    /** 5 mốc trục ngang (4 mốc + "Now") theo múi giờ của máy; 1H dùng nhãn tương đối từ server (-45m...). */
    private static String[] localLabels(int range) {
        long spanMs;
        String pattern;
        switch (range) {
            case 0: spanMs = 3600_000L; pattern = "HH:mm"; break;
            case 1: spanMs = 24L * 3600_000; pattern = "HH:mm"; break;
            case 2: spanMs = 7L * 86400_000; pattern = "d/M"; break;
            case 3: spanMs = 30L * 86400_000; pattern = "d/M"; break;
            default: return null;
        }
        java.text.SimpleDateFormat f = new java.text.SimpleDateFormat(pattern, java.util.Locale.getDefault());
        long now = System.currentTimeMillis(), from = now - spanMs;
        String[] out = new String[5];
        for (int i = 0; i < 4; i++) out[i] = f.format(new java.util.Date(from + spanMs * i / 4));
        out[4] = I18n.t("Bây giờ");
        return out;
    }

    /** "CPU cao nhất 100% lúc 20:31 hôm nay · RAM cao nhất 52% lúc 14:05 hôm qua" – trả lời câu "lúc nào tăng cao". */
    private static String peakNote(Models.Metrics m) {
        if (!m.hasData || m.cpuPeakAtMs <= 0) return I18n.t("Chưa có số liệu trong khoảng này.");
        return I18n.t("CPU cao nhất ") + Math.round(m.cpuPeak) + I18n.t("% lúc ") + when(m.cpuPeakAtMs)
                + I18n.t("\nRAM cao nhất ") + Math.round(m.ramPeak) + I18n.t("% lúc ") + when(m.ramPeakAtMs);
    }

    private boolean hotExpanded = false;

    /** "Các lần CPU vượt 85%": mặc định 3 lần nặng nhất, bấm "Xem tất cả" để mở hết (mới nhất trước). */
    private void hotList(final Models.Metrics m) {
        LinearLayout box = v(R.id.pf_hot);
        box.removeAllViews();
        java.util.List<Models.HotEpisode> all = m.hotEpisodes != null ? new java.util.ArrayList<>(m.hotEpisodes) : new java.util.ArrayList<>();
        if (!m.hasData) { box.setVisibility(View.GONE); return; }
        box.setVisibility(View.VISIBLE);
        long thr = Math.round(m.hotThreshold > 0 ? m.hotThreshold : 85);
        TextView title = new TextView(act());
        title.setTextSize(13); title.setTextColor(C.TEXT);
        title.setTypeface(android.graphics.Typeface.create("sans-serif-medium", android.graphics.Typeface.NORMAL));
        box.addView(title);
        if (all.isEmpty()) {
            title.setText(I18n.t("Không có lần nào CPU vượt ") + thr + I18n.t("% trong khoảng này ✓"));
            title.setTextColor(C.GREEN);
            return;
        }
        java.util.List<Models.HotEpisode> show;
        if (hotExpanded) {
            java.util.Collections.reverse(all);                                   // mới nhất trước
            show = all;
            title.setText(I18n.t("Tất cả ") + all.size() + I18n.t(" lần CPU vượt ") + thr + I18n.t("% (mới nhất trước)"));
        } else {
            java.util.List<Models.HotEpisode> top = new java.util.ArrayList<>(all);
            java.util.Collections.sort(top, (a, b) -> a.peak != b.peak ? Double.compare(b.peak, a.peak) : Integer.compare(b.minutes, a.minutes));
            show = top.subList(0, Math.min(3, top.size()));
            title.setText(all.size() <= 3 ? I18n.t("Các lần CPU vượt ") + thr + "%" : (I18n.isEn() ? "3 heaviest times CPU went above " + thr + "%" : "3 lần CPU vượt " + thr + "% nặng nhất"));
        }
        java.text.SimpleDateFormat hm = new java.text.SimpleDateFormat("HH:mm", java.util.Locale.getDefault());
        for (Models.HotEpisode e : show) {
            TextView t = new TextView(act());
            t.setTextSize(12); t.setTextColor(C.TEXT); t.setLineSpacing(0, 1.15f);
            String day = when(e.startMs).replaceFirst("^\\d{2}:\\d{2} ", "");   // "hôm nay" / "hôm qua" / "ngày 3/12"
            t.setText("•  " + hm.format(new java.util.Date(e.startMs)) + " – " + hm.format(new java.util.Date(e.endMs)) + " " + day
                    + "  ·  " + e.minutes + I18n.t(" phút  ·  cao nhất ") + Math.round(e.peak) + "%");
            t.setPadding(0, UI.dp(4), 0, 0);
            box.addView(t);
        }
        if (all.size() > 3) {
            TextView more = new TextView(act());
            more.setTextSize(12); more.setTextColor(C.CYAN);
            more.setTypeface(android.graphics.Typeface.create("sans-serif-medium", android.graphics.Typeface.NORMAL));
            more.setText(hotExpanded ? I18n.t("Thu gọn") : I18n.t("Xem tất cả (") + all.size() + ") →");
            more.setPadding(0, UI.dp(8), 0, UI.dp(4));
            more.setOnClickListener(x -> { hotExpanded = !hotExpanded; hotList(m); });
            box.addView(more);
        }
        View gap = new View(act());
        gap.setLayoutParams(new LinearLayout.LayoutParams(1, UI.dp(6)));
        box.addView(gap);
    }

    private static String when(long ms) {
        java.util.Calendar c = java.util.Calendar.getInstance(), t = java.util.Calendar.getInstance();
        t.setTimeInMillis(ms);
        String hm = new java.text.SimpleDateFormat("HH:mm", java.util.Locale.getDefault()).format(new java.util.Date(ms));
        int dd = c.get(java.util.Calendar.DAY_OF_YEAR) - t.get(java.util.Calendar.DAY_OF_YEAR)
                + 365 * (c.get(java.util.Calendar.YEAR) - t.get(java.util.Calendar.YEAR));
        if (dd == 0) return hm + I18n.t(" hôm nay");
        if (dd == 1) return hm + I18n.t(" hôm qua");
        return hm + " ngày " + new java.text.SimpleDateFormat("d/M", java.util.Locale.getDefault()).format(new java.util.Date(ms));
    }

    private void containers() {
        LinearLayout list = v(R.id.sc_list);
        list.removeAllViews();
        int n = 0;
        if (Session.overview != null && Session.overview.containers != null) {
            for (final Models.ContainerDto c : Session.overview.containers) {
                if (c.serverId != srv) continue;
                if (n > 0) addDivider(list);
                View it = UI.inflate(list, R.layout.item_top);
                boolean running = "Running".equalsIgnoreCase(c.status);
                DashboardFragment.bindContainerRow(it, c, c.name + " · " + (running ? "Running" : "Stopped"));
                it.setOnClickListener(x -> nav().go("container", c.serverId + "/" + c.name));
                list.addView(it);
                n++;
            }
        }
        ((TextView) v(R.id.sc_title)).setText("Containers (" + n + ")");
        tap(R.id.sc_all, () -> { Store.contServer = srv; nav().tab(1); });
    }

    private void addDivider(LinearLayout list) {
        View div = new View(requireContext());
        div.setBackgroundColor(C.STROKE);
        list.addView(div, new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, UI.dp(1)));
    }
}
