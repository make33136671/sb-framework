#!/usr/bin/env bash
# ═══════════════════════════════════════════════════════════════
#  SB Framework 测试环境 —— 更新脚本（在 110 宿主机执行）
#
#  用法：
#    ./update.sh backend  <后端压缩包.tgz>   更新 .NET 后端并重启
#    ./update.sh frontend <前端压缩包.tgz>   更新前端静态文件（立即生效）
#    ./update.sh restart                     只重启容器
#    ./update.sh status                      查看运行状态
#
#  目录约定（都能直接从宿主机改）：
#    /opt/sbtest/app           后端产物
#    /opt/sbtest/deploy/dist   前端静态文件
#    /opt/sbtest/data          持久化数据
#    /opt/sbtest/logs          日志
# ═══════════════════════════════════════════════════════════════
set -euo pipefail

BASE=/opt/sbtest
CONTAINER=sbtest
SERVICE_URL=http://127.0.0.1:9300

log()  { printf '\033[36m[%s]\033[0m %s\n' "$(date +%H:%M:%S)" "$*"; }
ok()   { printf '\033[32m  ✓\033[0m %s\n' "$*"; }
fail() { printf '\033[31m  ✗ %s\033[0m\n' "$*" >&2; exit 1; }

wait_healthy() {
    log "等待服务就绪（最多 120 秒）…"
    for _ in $(seq 1 40); do
        if curl -fsS -m 3 "$SERVICE_URL/admin/setup/status" >/dev/null 2>&1; then
            ok "服务已就绪：$SERVICE_URL"
            return 0
        fi
        sleep 3
    done
    fail "服务未在预期时间内就绪，请查看：docker logs $CONTAINER --tail 50"
}

cmd_update_backend() {
    local pkg=$1
    [[ -f $pkg ]] || fail "压缩包不存在：$pkg"

    log "备份当前后端 → $BASE/app.bak"
    rm -rf "$BASE/app.bak"
    [[ -d $BASE/app ]] && cp -a "$BASE/app" "$BASE/app.bak"

    log "解压新后端到 $BASE/app"
    # 保留 data 目录里的运行期状态（installed.lock 等），先备份再解压
    local keep_lock=""
    [[ -f $BASE/app/installed.lock ]] && keep_lock=$(mktemp) && cp "$BASE/app/installed.lock" "$keep_lock"

    find "$BASE/app" -mindepth 1 -maxdepth 1 -exec rm -rf {} +
    tar xzf "$pkg" -C "$BASE/app"

    # 恢复 installed.lock（重新安装才需要删它）
    [[ -n $keep_lock ]] && cp "$keep_lock" "$BASE/app/installed.lock" && rm -f "$keep_lock"
    # 恢复部署用的 appsettings.json（解压包里的会覆盖）
    if [[ -f $BASE/app.bak/appsettings.json ]]; then
        cp "$BASE/app.bak/appsettings.json" "$BASE/app/appsettings.json"
        ok "已保留现有 appsettings.json（数据库连接等配置不丢）"
    fi

    log "重启容器"
    docker restart "$CONTAINER" >/dev/null
    wait_healthy
}

cmd_update_frontend() {
    local pkg=$1
    [[ -f $pkg ]] || fail "压缩包不存在：$pkg"

    log "备份当前前端 → $BASE/dist.bak"
    rm -rf "$BASE/dist.bak"
    [[ -d $BASE/deploy/dist ]] && cp -a "$BASE/deploy/dist" "$BASE/dist.bak"

    log "解压新前端到 $BASE/deploy/dist"
    find "$BASE/deploy/dist" -mindepth 1 -maxdepth 1 -exec rm -rf {} +
    tar xzf "$pkg" -C "$BASE/deploy/dist"

    ok "前端已更新（静态文件，无需重启即可生效）"
    curl -fsS -m 5 -o /dev/null "$SERVICE_URL/" && ok "首页可访问：$SERVICE_URL"
}

cmd_restart() {
    log "重启 $CONTAINER"
    docker restart "$CONTAINER" >/dev/null
    wait_healthy
}

cmd_status() {
    echo "── 容器 ────────────────────────────────────"
    docker ps --filter "name=$CONTAINER" --format "  {{.Names}}  {{.Status}}  {{.Ports}}"
    echo "── 接口 ────────────────────────────────────"
    for p in / /admin/setup/status /health; do
        printf '  %-24s %s\n' "$p" "$(curl -s -m 5 -o /dev/null -w '%{http_code}' "$SERVICE_URL$p" 2>/dev/null || echo ERR)"
    done
    echo "── 磁盘 ────────────────────────────────────"
    du -sh "$BASE/app" "$BASE/deploy/dist" "$BASE/data" "$BASE/logs" 2>/dev/null | sed 's/^/  /'
}

case "${1:-}" in
    backend)  cmd_update_backend  "${2:?-需要后端压缩包路径}" ;;
    frontend) cmd_update_frontend "${2:?-需要前端压缩包路径}" ;;
    restart)  cmd_restart ;;
    status)   cmd_status ;;
    *) sed -n '2,20p' "$0" | sed 's/^# \{0,1\}//'; exit 1 ;;
esac
