package com.example.netops.net;

import java.io.IOException;
import java.util.concurrent.TimeUnit;

import okhttp3.Authenticator;
import okhttp3.OkHttpClient;
import okhttp3.Request;
import okhttp3.Response;
import okhttp3.Route;
import retrofit2.Retrofit;
import retrofit2.converter.gson.GsonConverterFactory;

public final class ApiClient {
    private ApiClient() {}

    /** Địa chỉ API trên Server 1 (HTTPS qua Caddy). Phải kết thúc bằng dấu / */
    public static final String BASE_URL = "https://netops-api.koreacentral.cloudapp.azure.com/";

    private static ApiService service, plainService;
    private static OkHttpClient authedHttp, wsHttp;

    /** Dùng cho các API cần đăng nhập: tự gắn JWT; JWT hết hạn (401) thì tự đổi refresh token rồi gọi lại. */
    public static synchronized ApiService get() {
        if (service == null) service = build(authedClient());
        return service;
    }

    /** OkHttp có gắn JWT (dùng cho tải file backup). */
    public static synchronized OkHttpClient authedClient() {
        if (authedHttp == null) authedHttp = new OkHttpClient.Builder()
                .connectTimeout(15, TimeUnit.SECONDS).readTimeout(180, TimeUnit.SECONDS)   // deploy (pull image) có thể lâu
                .addInterceptor(chain -> {
                    Request r = chain.request();
                    String t = Session.token;
                    if (r.header("Authorization") == null && t != null)
                        r = r.newBuilder().header("Authorization", "Bearer " + t).build();
                    return chain.proceed(r);
                })
                .authenticator(new TokenAuthenticator()).build();
        return authedHttp;
    }

    /** OkHttp cho WebSocket (SignalR): giữ kết nối, ping 20 giây. */
    public static synchronized OkHttpClient wsClient() {
        if (wsHttp == null) wsHttp = new OkHttpClient.Builder()
                .connectTimeout(15, TimeUnit.SECONDS).readTimeout(0, TimeUnit.SECONDS)
                .pingInterval(20, TimeUnit.SECONDS).build();
        return wsHttp;
    }

    /** Không có Authenticator: dùng cho login / refresh / logout. */
    public static synchronized ApiService plain() {
        if (plainService == null) plainService = build(new OkHttpClient.Builder()
                .connectTimeout(15, TimeUnit.SECONDS).readTimeout(30, TimeUnit.SECONDS).build());
        return plainService;
    }

    private static ApiService build(OkHttpClient client) {
        return new Retrofit.Builder().baseUrl(BASE_URL).client(client)
                .addConverterFactory(GsonConverterFactory.create()).build().create(ApiService.class);
    }

    /** Lấy JWT mới bằng refresh token (gọi đồng bộ, dùng chung cho HTTP và SignalR). */
    public static boolean refreshNow() throws IOException {
        synchronized (Session.class) {
            String rt = Session.refreshToken;
            if (rt == null) return false;
            retrofit2.Response<AuthModels.Tokens> r = plain().refresh(new AuthModels.RefreshRequest(rt)).execute();
            if (r.isSuccessful() && r.body() != null && r.body().token != null) {
                Session.update(r.body());
                return true;
            }
            if (r.code() == 401) Session.clear();            // phiên đã bị thu hồi/hết hạn
            return false;
        }
    }

    /** Khi server trả 401 cho request có JWT: lấy JWT mới bằng refresh token rồi thử lại đúng 1 lần. */
    private static final class TokenAuthenticator implements Authenticator {
        @Override public Request authenticate(Route route, Response response) throws IOException {
            Request req = response.request();
            String sent = req.header("Authorization");
            if (sent == null) return null;                       // login sai mật khẩu: không refresh
            if (response.priorResponse() != null) return null;   // đã thử lại rồi, tránh lặp vô hạn
            synchronized (Session.class) {
                String cur = Session.token;
                if (cur != null && !sent.equals("Bearer " + cur))  // luồng khác vừa refresh xong
                    return req.newBuilder().header("Authorization", "Bearer " + cur).build();
                if (refreshNow())
                    return req.newBuilder().header("Authorization", "Bearer " + Session.token).build();
                return null;
            }
        }
    }
}
