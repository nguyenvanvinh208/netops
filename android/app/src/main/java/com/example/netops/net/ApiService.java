package com.example.netops.net;

import java.util.List;

import okhttp3.ResponseBody;
import retrofit2.Call;
import retrofit2.http.Body;
import retrofit2.http.DELETE;
import retrofit2.http.GET;
import retrofit2.http.Header;
import retrofit2.http.POST;
import retrofit2.http.PUT;
import retrofit2.http.Path;
import retrofit2.http.Query;

/**
 * Toàn bộ API của backend. Các API cần đăng nhập không cần truyền header:
 * ApiClient tự gắn "Authorization: Bearer <JWT>" và tự refresh khi JWT hết hạn.
 */
public interface ApiService {
    // ----- đăng nhập -----
    @POST("api/Auth/verify-email")
    Call<AuthModels.Tokens> verifyEmail(@Body AuthModels.VerifyEmailRequest body);

    @POST("api/Auth/resend-code")
    Call<AuthModels.Msg> resendCode(@Body AuthModels.EmailRequest body);

    @POST("api/Auth/login")
    Call<AuthModels.Tokens> login(@Body AuthModels.LoginRequest body);

    @POST("api/Auth/refresh")
    Call<AuthModels.Tokens> refresh(@Body AuthModels.RefreshRequest body);

    @POST("api/Auth/logout")
    Call<AuthModels.Msg> logout(@Body AuthModels.RefreshRequest body);

    @GET("api/Auth/devices")
    Call<List<Models.Device>> devices();

    @DELETE("api/Auth/devices/{id}")
    Call<AuthModels.Msg> revokeDevice(@Path("id") String id);

    // ----- quên mật khẩu -----
    @POST("api/Auth/forgot-password")
    Call<AuthModels.Msg> forgotPassword(@Body AuthModels.EmailRequest body);

    @POST("api/Auth/verify-reset-code")
    Call<AuthModels.ResetGrant> verifyResetCode(@Body AuthModels.VerifyResetRequest body);

    @POST("api/Auth/reset-password")
    Call<AuthModels.Msg> resetPassword(@Body AuthModels.ResetRequest body);

    // ----- dashboard / server -----
    @GET("api/Home/overview")
    Call<Models.Overview> overview(@Header("Authorization") String bearer);

    @GET("api/Servers/{id}/metrics")
    Call<Models.Metrics> metrics(@Path("id") int serverId, @Query("range") String range);

    // ----- containers -----
    @GET("api/Containers")
    Call<Models.ContainerList> containers(@Query("serverId") Integer serverId);

    @GET("api/Containers/{sid}/{name}")
    Call<Models.ContainerDetail> container(@Path("sid") int serverId, @Path("name") String name);

    @GET("api/Containers/{sid}/{name}/logs")
    Call<Models.Logs> logs(@Path("sid") int serverId, @Path("name") String name, @Query("tail") int tail);

    @POST("api/Containers/{sid}/{name}/{action}")
    Call<AuthModels.Msg> containerAction(@Path("sid") int serverId, @Path("name") String name, @Path("action") String action);

    @DELETE("api/Containers/{sid}/{name}")
    Call<AuthModels.Msg> removeContainer(@Path("sid") int serverId, @Path("name") String name);

    @PUT("api/Containers/{sid}/{name}/policy")
    Call<AuthModels.Msg> setPolicy(@Path("sid") int serverId, @Path("name") String name, @Body Models.PolicyRequest body);

    @POST("api/Containers/deploy")
    Call<AuthModels.Msg> deploy(@Body Models.DeployRequest body);

    @GET("api/Images")
    Call<Models.ImagesResp> images(@Query("refresh") boolean refresh);

    // ----- alerts / healing -----
    @GET("api/Alerts")
    Call<Models.AlertsResp> alerts(@Query("filter") String filter, @Query("take") int take);

    @GET("api/Alerts/{id}")
    Call<Models.AlertDetail> alert(@Path("id") int id);

    @POST("api/Alerts/{id}/ack")
    Call<AuthModels.Msg> ackAlert(@Path("id") int id);

    @POST("api/Alerts/{id}/resolve")
    Call<AuthModels.Msg> resolveAlert(@Path("id") int id);

    @GET("api/Healing")
    Call<Models.HealingResp> healing(@Query("take") int take);

    @GET("api/Healing/rules")
    Call<Models.Rules> healingRules();

    // ----- database / backup -----
    @GET("api/Databases")
    Call<List<Models.DbInfo>> databases();

    @GET("api/Databases/{key}/backups")
    Call<Models.BackupsResp> backups(@Path("key") String key, @Query("take") int take);

    @POST("api/Databases/{key}/backups")
    Call<Models.TriggerResp> triggerBackup(@Path("key") String key, @Body Models.TriggerRequest body);

    @PUT("api/Databases/{key}/schedule")
    Call<Models.Schedule> saveSchedule(@Path("key") String key, @Body Models.Schedule body);

    @POST("api/Backups/{id}/restore")
    Call<AuthModels.Msg> restore(@Path("id") int backupId);

    @DELETE("api/Backups/{id}")
    Call<AuthModels.Msg> deleteBackup(@Path("id") int backupId);

    // ----- ssh keys -----
    @GET("api/SshKeys")
    Call<Models.SshKeysResp> sshKeys();

    @DELETE("api/SshKeys/{id}")
    Call<AuthModels.Msg> revokeKey(@Path("id") int id);

    // ----- profile / settings -----
    @GET("api/Profile/me")
    Call<Models.Profile> me();

    @PUT("api/Profile/update")
    Call<Models.ProfileResp> updateProfile(@Body Models.ProfileUpdate body);

    @PUT("api/Profile/settings")
    Call<Models.Profile> saveSettings(@Body Models.SettingsRequest body);

    /** Đổi mật khẩu của chính mình (cần mật khẩu cũ). Body: { oldPassword, newPassword } */
    @PUT("api/Profile/change-password")
    Call<AuthModels.Msg> changePassword(@Body java.util.Map<String, String> body);

    @GET("health")
    Call<ResponseBody> health();

    // ----- hạ tầng -----
    @GET("api/Infra/status")
    Call<Models.InfraStatus> infraStatus();

    @GET("api/Infra/servers")
    Call<List<Models.InfraServer>> infraServers();

    @GET("api/Infra/actions")
    Call<List<Models.InfraAction>> infraActions(@Query("take") int take);

    @POST("api/Infra/servers/{id}/actions")
    Call<AuthModels.Msg> infraAct(@Path("id") int id, @Body Models.InfraActRequest body);

    @POST("api/Infra/actions/{id}/approve")
    Call<AuthModels.Msg> infraApprove(@Path("id") int id);

    @POST("api/Infra/actions/{id}/reject")
    Call<AuthModels.Msg> infraReject(@Path("id") int id);

    @PUT("api/Infra/servers/{id}/policy")
    Call<AuthModels.Msg> infraPolicy(@Path("id") int id, @Body java.util.Map<String, Object> body);

    @POST("api/Infra/servers")
    Call<AuthModels.Msg> infraCreate(@Body Models.InfraCreateRequest body);

    @DELETE("api/Infra/servers/{id}")
    Call<AuthModels.Msg> infraDelete(@Path("id") int id);
}
