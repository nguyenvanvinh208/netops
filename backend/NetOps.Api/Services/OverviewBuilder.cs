namespace NetOps.Api.Services
{
    /// <summary>Dựng JSON tổng quan (Dashboard) từ các snapshot. Dùng chung cho API và sự kiện realtime "metrics".</summary>
    public static class OverviewBuilder
    {
        public static object Build(List<ServerSnapshot> snaps, HealingOptions o)
        {
            var servers = snaps.Select(s => new
            {
                id = s.Id,
                name = s.Name,
                ipAddress = s.Host,
                status = s.Online ? "Running" : "Offline",
                cpu = Math.Round(s.Cpu),
                ram = Math.Round(s.Ram),
                disk = Math.Round(s.Disk),
                uptime = s.UptimeSeconds,
                ramTotalMb = s.RamTotalMb,
                ramFreeMb = s.RamFreeMb,
                diskTotalGb = Math.Round(s.DiskTotalKb / 1024d / 1024d, 1),
                diskUsedGb = Math.Round(s.DiskUsedKb / 1024d / 1024d, 1)
            }).ToList();

            int cid = 0;
            var containers = snaps.SelectMany(s => s.Containers.Select(c => new
            {
                id = ++cid,
                name = c.Name,
                image = c.Image,
                status = c.Status,
                serverId = s.Id,
                cpu = Math.Round(c.Cpu, 1),
                mem = Math.Round(c.Mem, 1),
                health = c.Health
            })).ToList();

            var attention = new List<object>();
            foreach (var s in snaps)
            {
                if (!s.Online)
                {
                    attention.Add(new { title = $"{s.Name} offline", sub = $"{s.Host} · không kết nối được SSH", severity = "critical", serverId = s.Id });
                    continue;
                }
                if (s.Cpu >= o.CpuThreshold) attention.Add(new { title = $"CPU cao trên {s.Name}", sub = $"CPU {Math.Round(s.Cpu)}%", severity = "critical", serverId = s.Id });
                if (s.Ram >= o.RamThreshold) attention.Add(new { title = $"RAM cao trên {s.Name}", sub = $"RAM {Math.Round(s.Ram)}%", severity = "critical", serverId = s.Id });
                if (s.Disk >= o.DiskThreshold) attention.Add(new { title = $"Ổ đĩa gần đầy trên {s.Name}", sub = $"Disk {Math.Round(s.Disk)}%", severity = "critical", serverId = s.Id });
                foreach (var c in s.Containers.Where(c => c.Status != "Running"))
                    attention.Add(new { title = $"Container {c.Name} đã dừng", sub = $"{s.Name} · {c.Image}", severity = "warning", serverId = s.Id });
                foreach (var c in s.Containers.Where(c => c.Health == "unhealthy"))
                    attention.Add(new { title = $"Container {c.Name} unhealthy", sub = $"{s.Name} · health check thất bại", severity = "warning", serverId = s.Id });
            }

            return new
            {
                totalServers = servers.Count,
                totalContainers = containers.Count,
                alerts = attention.Count,
                servers,
                containers,
                attention,
                updatedAt = DateTime.UtcNow
            };
        }
    }
}
