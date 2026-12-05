package com.example.netops.net;

import java.util.List;

/** Các lớp dữ liệu khớp JSON của backend (tên field = tên JSON, Gson tự map). */
public final class Models {
    private Models() {}

    // ------------------------------------------------------------------ overview
    public static class ServerDto {
        public int id;
        public String name, ipAddress, status;
        public double cpu, ram, disk;   // phần trăm, đo thật bằng SSH
        public long uptime;             // giây
        public long ramTotalMb, ramFreeMb;
        public double diskTotalGb, diskUsedGb;
    }
    public static class ContainerDto {
        public int id, serverId;
        public String name, image, status, health;
        public double cpu, mem;         // % CPU / % RAM của container
    }
    public static class AttentionDto {
        public String title, sub, severity; // severity: critical | warning
        public int serverId;
    }
    public static class Overview {
        public int totalServers, totalContainers, alerts;
        public List<ServerDto> servers;
        public List<ContainerDto> containers;
        public List<AttentionDto> attention;
        public String updatedAt;
    }

    // ------------------------------------------------------------------ servers
    /** 1 lần quá tải: CPU ≥ ngưỡng liên tục từ startMs tới endMs. */
    public static class HotEpisode { public long startMs, endMs; public int minutes; public double peak; }

    public static class Metrics {
        public int serverId, samples;
        public String range;
        public boolean hasData;
        public double[] cpu, ram;
        public Double[] cpuPts, ramPts, cpuMaxPts;   // null trong mảng = không có mẫu đo ở khoảng đó
        public long fromMs, stepMs, cpuPeakAtMs, ramPeakAtMs;   // epoch ms (UTC) – đổi sang giờ điện thoại khi hiển thị
        public double ramPeak;
        public double hotThreshold;
        public List<HotEpisode> hotEpisodes;   // các lần CPU vượt ngưỡng, cũ -> mới
        public List<String> labels;
        public double cpuAvg, cpuPeak, cpuMin, ramAvg;
    }

    // ------------------------------------------------------------------ containers
    public static class ContainerItem {
        public int serverId;
        public String serverName, name, image, status, state, statusText, health, memUsage, ports, desired;
        public double cpu, mem;
        public boolean autoHeal, isProtected;
        public boolean running() { return "Running".equalsIgnoreCase(status); }
        public String key() { return serverId + "/" + name; }
    }
    public static class ContainerList {
        public String updatedAt;
        public List<ContainerItem> items;
    }
    public static class ContainerDetail {
        public int serverId, restartCount, healCount;
        public Integer exitCode;
        public String serverName, name, image, imageId, restartPolicy, startedAt, createdAt, state, status, statusText, health, memUsage, desired;
        public List<String> ports;
        public double cpu, mem;
        public long serverRamTotalMb;
        public boolean autoHeal, isProtected;
        public boolean running() { return "Running".equalsIgnoreCase(status); }
    }
    public static class Logs { public List<String> lines; }
    public static class PolicyRequest {
        public boolean autoHeal;
        public PolicyRequest(boolean a) { autoHeal = a; }
    }

    public static class ImageItem {
        public String repository, tag, fullName, digest, size, pushedAt, source;
        public long sizeBytes;
    }
    public static class ImagesResp {
        public String source, registry, error, totalSize, syncedAt;
        public boolean online;
        public int count;
        public List<ImageItem> items;
    }
    public static class DeployRequest {
        public int serverId;
        public String name, image, restartPolicy = "unless-stopped";
        public List<String> ports;
        public boolean autoHeal, replaceExisting;
    }

    // ------------------------------------------------------------------ alerts / healing
    public static class AlertDto {
        public int id, serverId;
        public String kind, severity, title, message, serverName, container, status, createdAt, resolvedAt, acknowledgedAt, acknowledgedBy;
        public Double value, peakValue;
        public long durationSeconds;
        public boolean active() { return "Active".equalsIgnoreCase(status); }
        public boolean critical() { return "critical".equalsIgnoreCase(severity); }
    }
    public static class AlertsResp {
        public int active, critical, resolved24h;
        public List<AlertDto> items;
    }
    public static class AlertDetail {
        public AlertDto alert;
        public int restarts;
        public List<String> logs;
    }

    public static class HealEvent {
        public int id, serverId, attempt;
        public String serverName, container, reason, action, result, message, createdAt;
        public double durationSeconds;
    }
    public static class HealingResp {
        public boolean enabled;
        public int today, todaySuccess, total;
        public double successRate;
        public List<HealEvent> items;
    }
    public static class Rules {
        public boolean enabled, healOnHighUsage;
        public int intervalSeconds, sustainedCycles, maxAttempts, windowMinutes;
        public double cpuThreshold, ramThreshold, diskThreshold, containerCpuThreshold, containerRamThreshold;
    }

    // ------------------------------------------------------------------ database / backup
    public static class BackupDto {
        public int id;
        public String dbKey, fileName, storage, size, kind, status, message, startedAt, finishedAt, createdBy;
        public long sizeBytes;
        public boolean compressed;
    }
    public static class Schedule {
        public String dbKey, frequency, storage, lastRunAt, nextRunAt;
        public boolean enabled, compress;
        public int hour, minute, retentionDays;
    }
    public static class RestoreStatus {
        public String status, message, user, startedAt, finishedAt;
        public int backupId;
    }
    public static class DbInfo {
        public String key, name, engine, database, container, serverName, health, error, version, size;
        public int serverId, connections, maxConnections;
        public long latencyMs, sizeBytes, transactions;
        public double cacheHit, diskPct, diskUsedGb, diskTotalGb;
        public BackupDto lastBackup;
        public boolean backupRunning, blobConfigured;
        public RestoreStatus restore;
        public Schedule schedule;
    }
    public static class BackupsResp {
        public int count;
        public long totalBytes;
        public String totalSize, latestAt;
        public List<BackupDto> items;
    }
    public static class TriggerRequest {
        public Boolean compress;
        public String storage;
        public TriggerRequest(Boolean compress, String storage) { this.compress = compress; this.storage = storage; }
    }
    public static class TriggerResp { public String message; public BackupDto backup; }

    // ------------------------------------------------------------------ ssh keys
    public static class KeyServer { public int id; public String name, host, user, access, lastCheck; }
    public static class SystemKey { public String name, keyType, fingerprint, status; public List<KeyServer> servers; }
    public static class SshKey {
        public int id;
        public String name, keyType, fingerprint, status, createdAt, expiresAt, revokedAt, createdBy;
        public List<KeyServer> servers;
    }
    public static class SshKeysResp { public SystemKey systemKey; public List<SshKey> keys; }

    // ------------------------------------------------------------------ profile / settings
    public static class Permissions { public String containers, database, backupRestore, sshKeys, users; }
    public static class UserSettings { public int pollSeconds; public boolean notifyEnabled, darkMode, biometric; }
    public static class Profile {
        public int id, avatar;
        public String email, role, displayName;
        public Permissions permissions;
        public UserSettings settings;
    }
    public static class ProfileUpdate {
        public String displayName;
        public Integer avatar;
        public ProfileUpdate(String displayName, Integer avatar) { this.displayName = displayName; this.avatar = avatar; }
    }
    public static class ProfileResp { public String message; public Profile profile; }
    public static class SettingsRequest {
        public Integer pollSeconds;
        public Boolean notifyEnabled, darkMode, biometric;
    }
    public static class Device { public String id, deviceName, createdAt, lastUsedAt; }

    // ----- hạ tầng (máy ảo Azure, tự sửa, nâng cấp, tạo server) -----
    public static class InfraVm { public String size, power, provisioning, location; }
    public static class InfraPolicy {
        public boolean autoRestart, autoRebuild, rebuildApproval, autoReinstall;
        public String scaleMode, maxSize;
    }
    public static class InfraAction {
        public int id, serverId;
        public String serverName, kind, trigger, status, title, reason, toSize, requestedBy, approvedBy, createdAt, lastLog;
        public Double durationSeconds;
        public boolean waiting() { return "AwaitingApproval".equals(status); }
    }
    public static class InfraServer {
        public int id, specs;
        public String name, host, role, azureVm, gpu, vmError;
        public boolean managed, self, online, needsGpu;
        public double cpu, ram, disk;
        public InfraVm vm;
        public InfraPolicy policy;
        public List<String> missing;
        public InfraAction pending;
    }
    public static class InfraAzure { public boolean ready; public String error, auth, resourceGroup, location, selfVm; }
    public static class InfraStatus { public InfraAzure azure; public boolean telegram; public List<String> sizeLadder; public String gpuSize; }
    public static class InfraActRequest {
        public String kind, size, container;
        public InfraActRequest(String kind, String size) { this.kind = kind; this.size = size; }
    }
    public static class InfraCreateRequest {
        public String name, role, size;
        public InfraCreateRequest(String name, String role, String size) { this.name = name; this.role = role; this.size = size; }
    }
}
