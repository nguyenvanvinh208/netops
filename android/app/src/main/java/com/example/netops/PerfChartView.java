package com.example.netops;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.Shader;
import android.util.AttributeSet;
import android.view.View;

/** Bieu do Performance: 2 duong CPU (cyan) + RAM (tim), toa do lay nguyen tu Figma. */
public class PerfChartView extends View {
    private final Paint grid = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint fillP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint lineP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private float[] cpu = new float[0], ram = new float[0], cpuPeak = new float[0];   // NaN = không có dữ liệu ở ô đó
    private float cpuTop, ramTop;
    private final Paint axis = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint dash = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint heal = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint peakP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint dotP = new Paint(Paint.ANTI_ALIAS_FLAG);

    public PerfChartView(Context c) { this(c, null); }
    public PerfChartView(Context c, AttributeSet a) { this(c, a, 0); }
    public PerfChartView(Context c, AttributeSet a, int s) {
        super(c, a, s);
        float d = UI.density();
        grid.setColor(C.STROKE); grid.setStrokeWidth(d); grid.setStyle(Paint.Style.STROKE);
        axis.setColor(C.DIM); axis.setTextSize(9f * d);
        dash.setColor(UI.alpha(C.RED, 0.7f)); dash.setStyle(Paint.Style.STROKE); dash.setStrokeWidth(d);
        dash.setPathEffect(new android.graphics.DashPathEffect(new float[]{4f * d, 3f * d}, 0));
        heal.setColor(C.RED); heal.setTextSize(9f * d); heal.setTextAlign(Paint.Align.RIGHT);
        fillP.setStyle(Paint.Style.FILL);
        lineP.setStyle(Paint.Style.STROKE); lineP.setStrokeWidth(2.5f * d); lineP.setStrokeCap(Paint.Cap.ROUND);
        peakP.setStyle(Paint.Style.STROKE); peakP.setStrokeWidth(1.4f * d); peakP.setStrokeCap(Paint.Cap.ROUND);
        dotP.setStyle(Paint.Style.FILL);
    }

    /** Dữ liệu thật theo %, có thể có ô null (không có mẫu đo: máy tắt, API chưa chạy...).
     *  Ô null để TRỐNG chứ không nối đường giả qua. cpuMax: đỉnh CPU từng ô, vẽ thành đường mảnh. */
    public void setSeries(Double[] cpuAvg, Double[] cpuMax, Double[] ramAvg) {
        this.cpu = toYn(cpuAvg); this.cpuPeak = toYn(cpuMax); this.ram = toYn(ramAvg);
        this.cpuTop = 0f; this.ramTop = 0f;
        invalidate();
    }

    private static float[] toYn(Double[] p) {
        if (p == null) return new float[0];
        float[] y = new float[p.length];
        for (int i = 0; i < p.length; i++)
            y[i] = p[i] == null ? Float.NaN : 4f + (float) (100 - Math.max(0, Math.min(100, p[i]))) * 1.82f;
        return y;
    }

    /** Du lieu that tinh theo % (0..100): doi sang toa do dp cua khung ve (100% o y=4dp, 0% o y=186dp). */
    public void setPercent(double[] cpuPct, double[] ramPct) {
        setData(toY(cpuPct), 0f, toY(ramPct), 0f);
    }

    private static float[] toY(double[] p) {
        if (p == null) return new float[0];
        float[] y = new float[p.length];
        for (int i = 0; i < p.length; i++) y[i] = 4f + (float) (100 - Math.max(0, Math.min(100, p[i]))) * 1.82f;
        return y;
    }

    public void setData(float[] cpu, float cpuTop, float[] ram, float ramTop) {
        this.cpu = cpu; this.cpuTop = cpuTop; this.ram = ram; this.ramTop = ramTop; this.cpuPeak = new float[0];
        invalidate();
    }

    /** Vẽ 1 chuỗi; chỗ NaN làm đứt đoạn. area=false: chỉ vẽ đường mảnh (dùng cho CPU đỉnh). */
    private void series(Canvas cv, float[] ys, float top, int color, float w, float h, float d, boolean area) {
        int n = ys.length;
        if (n < 2) return;
        float dx = w / (n - 1);
        int i = 0;
        while (i < n) {
            while (i < n && Float.isNaN(ys[i])) i++;
            if (i >= n) break;
            int a = i;
            while (i < n && !Float.isNaN(ys[i])) i++;
            int b = i - 1;                                   // đoạn liền [a..b]
            if (a == b) {                                    // chỉ 1 điểm: vẽ chấm
                dotP.setColor(area ? color : UI.alpha(color, 0.6f));
                cv.drawCircle(a * dx, (top + ys[a]) * d, (area ? 2.5f : 1.8f) * d, dotP);
                continue;
            }
            Path line = new Path();
            float minY = Float.MAX_VALUE;
            line.moveTo(a * dx, (top + ys[a]) * d);
            for (int k = a; k < b; k++) {
                float x0 = k * dx, y0 = (top + ys[k]) * d, x1 = (k + 1) * dx, y1 = (top + ys[k + 1]) * d;
                line.cubicTo(x0 + dx / 2f, y0, x1 - dx / 2f, y1, x1, y1);
                minY = Math.min(minY, Math.min(y0, y1));
            }
            if (area) {
                Path ar = new Path(line);
                ar.lineTo(b * dx, h); ar.lineTo(a * dx, h); ar.close();
                fillP.setShader(new LinearGradient(0, minY, 0, h, UI.alpha(color, 0.32f), UI.alpha(color, 0f), Shader.TileMode.CLAMP));
                cv.drawPath(ar, fillP);
                lineP.setColor(color);
                cv.drawPath(line, lineP);
            } else {
                peakP.setColor(UI.alpha(color, 0.6f));
                cv.drawPath(line, peakP);
            }
        }
    }

    @Override protected void onDraw(Canvas cv) {
        float d = UI.density(), w = getWidth(), h = getHeight();
        for (int i = 0; i < 4; i++) { float y = (4f + i * 60.67f) * d; cv.drawLine(0, y, w, y, grid); }
        series(cv, ram, ramTop, C.VIOLET, w, h, d, true);
        series(cv, cpu, cpuTop, C.CYAN, w, h, d, true);
        if (cpuPeak.length > 0) series(cv, cpuPeak, 0f, C.CYAN, w, h, d, false);
        String[] yl = {"100%", "67%", "33%", "0%"};
        float[] yt = {6f, 67f, 127f, 175f};
        for (int i = 0; i < 4; i++) cv.drawText(yl[i], 0, (yt[i] + 8f) * d, axis);
        float ty = 31.3f * d;
        Path th = new Path(); th.moveTo(0, ty); th.lineTo(w, ty);
        cv.drawPath(th, dash);
        cv.drawText("auto-heal 85%", w, 28f * d, heal);
    }
}
