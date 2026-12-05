package com.example.netops;

import com.example.netops.net.AuthModels;
import com.example.netops.net.Session;

import retrofit2.Call;
import retrofit2.Callback;
import retrofit2.Response;

/** Gọi API gọn: tự bỏ qua kết quả nếu màn hình đã đóng, tự báo lỗi, 401 thì về màn đăng nhập. */
public final class Net {
    private Net() {}

    public interface Ok<T> { void on(T body); }
    public interface Fail { void on(int code, String message); }

    public static <T> void call(BaseFragment f, Call<T> call, Ok<T> ok) { call(f, call, ok, null); }

    public static <T> void call(final BaseFragment f, Call<T> call, final Ok<T> ok, final Fail fail) {
        call.enqueue(new Callback<T>() {
            @Override public void onResponse(Call<T> c, Response<T> r) {
                if (f != null && !f.isAdded()) return;
                if (r.isSuccessful()) { ok.on(r.body()); return; }
                String msg;
                if (r.code() == 401) {
                    Session.clear();
                    Store.say(I18n.t("Phiên đăng nhập hết hạn"));
                    Nav.get().replace("login");
                    return;
                } else if (r.code() == 403) {
                    String m = AuthModels.err(r).message;   // errorBody chỉ đọc được 1 lần
                    msg = m != null ? m : I18n.t("Vai trò của bạn không có quyền làm việc này");
                } else {
                    msg = AuthModels.errText(r, I18n.t("Lỗi máy chủ"));
                }
                if (fail != null) fail.on(r.code(), msg); else Store.say(msg);
            }

            @Override public void onFailure(Call<T> c, Throwable t) {
                if (f != null && !f.isAdded()) return;
                if (fail != null) fail.on(0, I18n.t("Không kết nối được máy chủ")); else Store.say(I18n.t("Không kết nối được máy chủ"));
            }
        });
    }
}
