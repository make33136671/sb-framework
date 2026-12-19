-- ═══════════════════════════════════════════════════════════════════════════
--  时间契约迁移：timestamp without time zone → timestamp with time zone
--
--  背景：旧契约里所有时间列是「不带时区的 timestamp」，值来自 AppTime.Now，
--        实际存的是「项目时区（Asia/Shanghai）的墙上时间」，但没有时区标记。
--        序列化层又把它当 UTC 贴 Z，导致 +8 双重偏移。
--
--  新契约：存储层一律 UTC，列类型 timestamp with time zone（timestamptz）。
--        所有写入一律 AppTime.UtcNow。
--
--  执行方式（PostgreSQL）：
--      docker exec -i -e PGPASSWORD=xxx postgres psql -U user -d db < TimeContract_Migration.sql
--
--  ⚠️ 先备份！本脚本会 UPDATE 全量时间列。
-- ═══════════════════════════════════════════════════════════════════════════

-- ── 0. 备份（把每张表的时间列整表 dump 一份，回滚用）──────────────────────
-- 建议执行前：pg_dump -Fc -d <db> -f backup_before_time_contract_$(date +%Y%m%d%H%M%S).dump

-- ── 1. 列类型转换：without time zone → with time zone ──────────────────────
-- 关键：`ALTER COLUMN ... TYPE timestamptz USING <cols> AT TIME ZONE '<旧墙上时间所在时区>'`
-- 会把「旧的墙上时间」解释成 <时区> 的本地时间，再换算成 UTC 存进 timestamptz。
-- 旧值写的是项目时区 Asia/Shanghai 的墙上时间，所以这里用 'Asia/Shanghai'。
-- 如果某个部署的 appsettings:TimeZone 不是 Asia/Shanghai，请把下面所有
-- 'Asia/Shanghai' 替换成该部署实际配置的时区。

DO $$
DECLARE
    r RECORD;
BEGIN
    FOR r IN
        SELECT table_schema, table_name, column_name
        FROM information_schema.columns
        WHERE data_type = 'timestamp without time zone'
          AND table_schema = 'public'
    LOOP
        EXECUTE format(
            'ALTER TABLE %I.%I ALTER COLUMN %I TYPE timestamptz USING %I AT TIME ZONE %L',
            r.table_schema, r.table_name, r.column_name, r.column_name, 'Asia/Shanghai'
        );
        RAISE NOTICE 'converted %.%.% -> timestamptz', r.table_schema, r.table_name, r.column_name;
    END LOOP;
END $$;

-- ── 2. 校验：确认已无 without time zone 的时间列 ───────────────────────────
-- SELECT table_name, column_name, data_type
--   FROM information_schema.columns
--  WHERE data_type LIKE 'timestamp%' AND table_schema = 'public'
--  ORDER BY table_name;

-- ── 3. 回滚（如需要）───────────────────────────────────────────────────────
-- 回滚到旧形态（会丢时区语义，回到「墙上时间」）：
--   ALTER TABLE "SB_Admin" ALTER COLUMN "CreatedTime" TYPE timestamp
--     USING "CreatedTime" AT TIME ZONE 'Asia/Shanghai';
-- （对所有列重复，或从备份 restore）

-- ── 4. 运行时影响 ──────────────────────────────────────────────────────────
-- · Npgsql 对 timestamptz 列接受 DateTimeKind.Utc 参数，并保留其 UTC 语义。
-- · 读出时 Npgsql 返回 Kind=Utc 的 DateTime（而不是旧的 Unspecified），
--   所以 UtcDateTimeJsonConverter 不需要再做「Unspecified 视为 UTC」的猜测。
-- · 旧代码里任何把 AppTime.Now 当「项目时区墙上时间」写库的地方，
--   现已被改为 AppTime.UtcNow（见同批代码改动）。

-- ── 5. 运行时保障（代码已实现）──────────────────────────────────────────────
-- FreeSql 的 PostgreSQL 默认把 DateTime 映成 timestamp without time zone，
-- 且 CodeFirst.SyncStructure（DatabaseSeeder 每次启动都会调用）会把已迁移的
-- timestamptz 列改回 timestamp。为此 SB.Framework.WebApi/Extensions/FreeSqlSetup.cs
-- 里注册了 Aop.ConfigEntityProperty：所有 DateTime / DateTime? 列的 DbType 强制为
-- "timestamptz"。有了这段，列类型在重启后不会被改回。
