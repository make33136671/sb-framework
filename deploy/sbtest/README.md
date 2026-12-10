# SB Framework 测试环境（110 Docker 部署）

**访问地址：<http://192.168.2.110:9300>** ｜ 账号 `admin` / `Admin@123456`

程序文件全部映射在宿主机 `/opt/sbtest` 下，**改宿主机文件即可更新**，不需要重新构建镜像。

---

## 1. 目录映射

| 宿主机路径 | 容器内 | 内容 | 更新后 |
|---|---|---|---|
| `/opt/sbtest/app` | `/app` | .NET 后端产物 | `docker restart sbtest` |
| `/opt/sbtest/deploy/dist` | `/frontend` | 前端静态文件 | **立即生效**（无需重启） |
| `/opt/sbtest/data` | `/app-data` | 持久化数据 | — |
| `/opt/sbtest/logs` | `/app-logs` | 后端日志（`api.out.log`） | — |
| `/opt/sbtest/deploy/nginx.conf` | `/etc/nginx/conf.d/default.conf` | 反向代理 / 静态托管 | `docker exec sbtest nginx -s reload` |
| `/opt/sbtest/deploy/supervisord.conf` | `/etc/supervisor/conf.d/sbtest.conf` | 进程守护 | `docker restart sbtest` |

## 2. 容器组成

单个容器 `sbtest`，由 supervisor 守护两个进程：

- **nginx**（容器 80 → 宿主机 9300）：托管前端 + 反代后端
  - `^~ /admin/` → 后端（管理面 API）
  - `^~ /api/` → 后端（用户面 API）
  - `^~ /storage/` → 后端静态目录（上传文件、品牌图）
  - 其余 → 前端 SPA（history 模式回退 `index.html`）
- **dotnet**（容器内 127.0.0.1:8080）：`SB.Framework.DevHost.dll`

> `^~` 前缀不能省：否则 `/storage/*.png` 会被下面的静态资源正则抢走，
> 跑去 `/frontend` 目录找文件而 404。

## 3. 依赖（复用 110 现有服务，不新建容器）

| 组件 | 地址 | 说明 |
|---|---|---|
| PostgreSQL 16 | `192.168.2.110:5432` | 库 `sb_test` / 用户 `sb_test` |
| Redis | `192.168.2.110:6379` | 缓存前缀 `sbtest:` |

连接配置在 `/opt/sbtest/app/appsettings.json`，改完 restart 容器即可生效。

## 4. 日常更新

```bash
# 更新后端（打包 → 上传 → 一条命令）
tar czf /tmp/backend.tgz -C <publish目录> .
scp /tmp/backend.tgz root@192.168.2.110:/tmp/
ssh root@192.168.2.110 '/opt/sbtest/deploy/update.sh backend /tmp/backend.tgz'

# 更新前端（静态文件，立即生效）
tar czf /tmp/frontend.tgz -C apps/web-antd/dist .
scp /tmp/frontend.tgz root@192.168.2.110:/tmp/
ssh root@192.168.2.110 '/opt/sbtest/deploy/update.sh frontend /tmp/frontend.tgz'

# 查看状态 / 手动重启
ssh root@192.168.2.110 '/opt/sbtest/deploy/update.sh status'
ssh root@192.168.2.110 '/opt/sbtest/deploy/update.sh restart'
```

`update.sh backend` 会**自动保留** `appsettings.json` 与 `installed.lock`，
并把旧版本备份到 `/opt/sbtest/app.bak`（回滚：`rm -rf app && mv app.bak app`，再 restart）。

## 5. 前端构建注意

`apps/web-antd/.env.production` 里 `VITE_GLOB_API_URL` 必须**留空**：
各 api 模块的请求路径已自带 `/admin` 或 `/api` 前缀，填 `/admin` 会变成 `/admin/admin/...` 双前缀 404。

```bash
pnpm build:antd     # 产物：apps/web-antd/dist
```

## 6. 首次安装（重装时才需要）

```bash
# 1. 删掉安装标记
ssh root@192.168.2.110 'rm -f /opt/sbtest/app/installed.lock && docker restart sbtest'

# 2. 调安装接口（约 10s）
curl -X POST http://192.168.2.110:9300/admin/setup/install \
  -H 'Content-Type: application/json' \
  -d '{"database":{"dbType":"PostgreSql","server":"192.168.2.110","port":"5432",
       "database":"sb_test","user":"sb_test","password":"sb_test_pwd"},
       "wipeDatabase":true,"passwordStorageMode":"Encrypted",
       "productCn":"SB 测试环境","productEn":"sbtest",
       "adminUsername":"admin","adminPassword":"Admin@123456"}'

# 3. 必须重启，才会加载 JWT 鉴权（installed.lock 只在启动时判定）
ssh root@192.168.2.110 'docker restart sbtest'
```

## 7. 排障

```bash
docker logs sbtest --tail 50              # supervisor + nginx 输出
tail -50 /opt/sbtest/logs/api.out.log     # 后端日志
docker exec sbtest nginx -t               # nginx 配置语法
docker exec sbtest pg_dump --version      # 备份工具是否就绪
curl -s http://192.168.2.110:9300/admin/setup/status   # {"installed":true|false}
```
