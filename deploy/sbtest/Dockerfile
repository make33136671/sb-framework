# ═══════════════════════════════════════════════════════════════
#  SB Framework 测试环境镜像
#
#  设计要点（用户要求）：程序文件全部从宿主机目录挂载，
#  更新 110 上的文件 + 重启容器即可生效，不需要重新构建镜像。
#
#  容器内职责：
#    nginx     → 托管前端静态文件 + 把 /admin、/api 反代到后端
#    supervisor → 守护 dotnet 后端进程
#
#  数据库/缓存不放进容器，直接用 110 上已有的 PostgreSQL(5432) / Redis(6379)。
# ═══════════════════════════════════════════════════════════════
FROM mcr.microsoft.com/dotnet/aspnet:10.0

ENV TZ=Asia/Shanghai \
    DOTNET_RUNNING_IN_CONTAINER=true \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_NOLOGO=1 \
    # 宿主机 inotify 额度紧张，配置热重载走轮询，避免启动时报 inotify 上限
    DOTNET_USE_POLLING_FILE_WATCHER=1

# nginx+supervisor：容器内进程编排；curl：健康检查；tzdata：时区
# postgresql-client：数据库备份/恢复需要 pg_dump / psql（后端调用外部客户端执行）
RUN apt-get update -o Acquire::Retries=5 \
 && apt-get install -y --no-install-recommends \
        nginx supervisor curl tzdata postgresql-client \
 && rm -rf /var/lib/apt/lists/* \
 && ln -snf /usr/share/zoneinfo/$TZ /etc/localtime && echo $TZ > /etc/timezone

# nginx / supervisor 配置（随镜像走；运行期可用宿主机挂载覆盖，见 docker-compose.yml）
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY supervisord.conf /etc/supervisor/conf.d/sbtest.conf

# 默认站点配置会监听 80，移除避免冲突
RUN rm -f /etc/nginx/sites-enabled/default

WORKDIR /app

# 程序与前端目录由 compose 从宿主机挂载：
#   /app         ← /opt/sbtest/app    .NET 后端产物
#   /app-data    ← /opt/sbtest/data   wwwroot/storage 等持久化数据
#   /app-logs    ← /opt/sbtest/logs   日志
#   /frontend    ← /opt/sbtest/deploy/dist  前端静态文件
RUN mkdir -p /app /app-data /app-logs /frontend /var/log/supervisor

EXPOSE 80 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=40s --retries=3 \
  CMD curl -fsS http://127.0.0.1:8080/admin/setup/status >/dev/null || exit 1

CMD ["/usr/bin/supervisord", "-c", "/etc/supervisor/supervisord.conf"]
