package com.example.netops;

import android.content.Context;
import android.view.View;
import android.view.ViewGroup;

/** Xếp các nút theo hàng, hết chỗ thì tự xuống dòng (thay cho hàng cuộn ngang bị cắt chữ ở màn hẹp).
 *  Khoảng cách lấy từ margin phải / trên của từng con (LinearLayout.LayoutParams hoặc MarginLayoutParams). */
public class FlowLayout extends ViewGroup {
    public FlowLayout(Context c) { super(c); }

    @Override protected void onMeasure(int wSpec, int hSpec) {
        int maxW = MeasureSpec.getSize(wSpec) - getPaddingLeft() - getPaddingRight();
        boolean unbounded = MeasureSpec.getMode(wSpec) == MeasureSpec.UNSPECIFIED;
        int x = 0, y = 0, lineH = 0, usedW = 0;
        for (int i = 0; i < getChildCount(); i++) {
            View ch = getChildAt(i);
            if (ch.getVisibility() == GONE) continue;
            // con không được rộng hơn cả hàng: chữ dài sẽ tự xuống dòng bên trong nút
            measureChildWithMargins(ch, wSpec, 0, hSpec, 0);
            MarginLayoutParams lp = (MarginLayoutParams) ch.getLayoutParams();
            int cw = ch.getMeasuredWidth() + lp.leftMargin + lp.rightMargin;
            int chh = ch.getMeasuredHeight() + lp.topMargin + lp.bottomMargin;
            if (!unbounded && x > 0 && x + cw > maxW) { y += lineH; x = 0; lineH = 0; }
            x += cw;
            lineH = Math.max(lineH, chh);
            usedW = Math.max(usedW, x);
        }
        int w = unbounded ? usedW + getPaddingLeft() + getPaddingRight() : MeasureSpec.getSize(wSpec);
        int h = y + lineH + getPaddingTop() + getPaddingBottom();
        setMeasuredDimension(w, resolveSize(h, hSpec));
    }

    @Override protected void onLayout(boolean changed, int l, int t, int r, int b) {
        int maxW = r - l - getPaddingRight();
        int x = getPaddingLeft(), y = getPaddingTop(), lineH = 0;
        for (int i = 0; i < getChildCount(); i++) {
            View ch = getChildAt(i);
            if (ch.getVisibility() == GONE) continue;
            MarginLayoutParams lp = (MarginLayoutParams) ch.getLayoutParams();
            int cw = ch.getMeasuredWidth() + lp.leftMargin + lp.rightMargin;
            int chh = ch.getMeasuredHeight() + lp.topMargin + lp.bottomMargin;
            if (x > getPaddingLeft() && x + cw > maxW) { y += lineH; x = getPaddingLeft(); lineH = 0; }
            ch.layout(x + lp.leftMargin, y + lp.topMargin, x + lp.leftMargin + ch.getMeasuredWidth(), y + lp.topMargin + ch.getMeasuredHeight());
            x += cw;
            lineH = Math.max(lineH, chh);
        }
    }

    @Override protected boolean checkLayoutParams(LayoutParams p) { return p instanceof MarginLayoutParams; }
    @Override public LayoutParams generateLayoutParams(android.util.AttributeSet a) { return new MarginLayoutParams(getContext(), a); }
    @Override protected LayoutParams generateDefaultLayoutParams() { return new MarginLayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT); }
    @Override protected LayoutParams generateLayoutParams(LayoutParams p) {
        return p instanceof MarginLayoutParams ? new MarginLayoutParams((MarginLayoutParams) p) : new MarginLayoutParams(p);
    }
}
