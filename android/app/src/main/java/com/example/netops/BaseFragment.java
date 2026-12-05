package com.example.netops;

import android.animation.Animator;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;
import androidx.fragment.app.Fragment;

import com.example.netops.net.Realtime;

import java.util.ArrayList;

/** Lop co so cho moi man hinh: nap layout XML, nut back chung, huy timer khi roi man hinh. */
public abstract class BaseFragment extends Fragment {
    protected View root;
    protected final Handler h = new Handler(Looper.getMainLooper());
    private final ArrayList<Animator> anims = new ArrayList<>();
    private final ArrayList<Object[]> subs = new ArrayList<>();

    protected abstract int layout();
    protected abstract void init();

    @Nullable
    @Override
    public View onCreateView(@NonNull LayoutInflater inflater, @Nullable ViewGroup container, @Nullable Bundle savedInstanceState) {
        root = inflater.inflate(layout(), container, false);
        return root;
    }

    @Override
    public void onViewCreated(@NonNull View view, @Nullable Bundle savedInstanceState) {
        super.onViewCreated(view, savedInstanceState);
        I18n.apply(root);                 // dịch chữ tĩnh trong layout theo ngôn ngữ đã chọn
        View back = root.findViewById(R.id.hdr_back);
        if (back != null) back.setOnClickListener(x -> nav().back());
        init();
    }

    @Override
    public void onDestroyView() {
        h.removeCallbacksAndMessages(null);
        for (Object[] sub : subs) Realtime.get().off((String) sub[0], (Realtime.Listener) sub[1]);
        subs.clear();
        for (Animator a : anims) a.cancel();
        anims.clear();
        super.onDestroyView();
    }

    protected <T extends View> T v(int id) { return root.findViewById(id); }
    protected Nav nav() { return Nav.get(); }
    protected MainActivity act() { return (MainActivity) requireActivity(); }
    protected String arg() { return getArguments() == null ? null : getArguments().getString("arg"); }

    protected void tap(int id, Runnable r) { v(id).setOnClickListener(x -> r.run()); }
    protected void later(long ms, Runnable r) { h.postDelayed(r, ms); }
    protected <A extends Animator> A keep(A a) { anims.add(a); return a; }

    /** Nghe sự kiện realtime (SignalR); tự hủy đăng ký khi rời màn hình. */
    protected void listen(String event, Realtime.Listener l) {
        Realtime.get().on(event, l);
        subs.add(new Object[]{event, l});
    }

    /** Lặp lại r mỗi ms mili-giây (dừng khi rời màn hình). */
    protected void every(final long ms, final Runnable r) {
        h.postDelayed(new Runnable() {
            @Override public void run() { r.run(); h.postDelayed(this, ms); }
        }, ms);
    }
}
