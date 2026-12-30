"""按 Windows 稍后看发送的请求检查混合媒体清单的执行计划。"""

import argparse
import asyncio
import json
import os
import statistics
import sys
import tempfile
from pathlib import Path
from time import perf_counter
from uuid import uuid4

from fastapi import FastAPI
from httpx import ASGITransport, AsyncClient
from sqlalchemy import event, text
from sqlalchemy.ext.asyncio import AsyncSession, create_async_engine
from sqlalchemy.schema import CreateIndex

sys.path.insert(0, str(Path(__file__).resolve().parents[3]))

from app.api.emby import queries  # noqa: E402
from app.cache import CacheManager  # noqa: E402
from app.config import Settings  # noqa: E402
from app.models import User  # noqa: E402
from app.models.media_parts import MediaStackPart  # noqa: E402
from app.schemas.emby.queries import EmbyItemsResponse  # noqa: E402
from app.services.auth.media_scope import MediaAccessScope  # noqa: E402
from scripts.benchmark_emby_inventory import duplicates, seed  # noqa: E402


async def prepare_progress(conn, size: int) -> list[str]:
    # 库存脚本精简了分段表。已看进度会反查同组分段，需要与迁移 204 一致的主段索引。
    index = next(
        i for i in MediaStackPart.__table__.indexes if i.name == "ix_media_stack_primary"
    )
    await conn.execute(CreateIndex(index))
    await conn.execute(
        text("INSERT INTO media_stack_parts(item_id,primary_id) VALUES (:part,:main)"),
        [{"part": f"m{n}", "main": f"m{n - 1}"} for n in range(197, size, 200)],
    )
    await conn.exec_driver_sql("ANALYZE media_stack_parts")
    # 每二十条包含一部剧，从库头、库中和库尾交错选择单集和影片。
    numbers = [(n * (size // 20 - 1) // 29) * 20 + (2 if n % 2 else 18) for n in range(30)]
    # 32 位十六进制外部 ID 在服务端同时匹配新旧标识，30 项会展开为 60 个候选。
    pairs = [{"old": f"m{n}", "new": f"{n:032x}"} for n in numbers]
    await conn.execute(
        text("UPDATE media_items SET id=:new,version_group_id=:new WHERE id=:old"), pairs,
    )
    await conn.exec_driver_sql("""
        INSERT INTO playback_states
            (id,user_id,item_id,position_ticks,played,favorite,hide_from_resume,
             play_count,updated_at,last_played_at)
        SELECT id,'viewer',id,245000000,false,false,false,0,'2026-01-01','2026-01-01'
        FROM media_items
    """)
    await conn.exec_driver_sql("ANALYZE playback_states")
    return [pair["new"] for pair in pairs]


async def measure(conn, client: AsyncClient, ids: list[str]) -> dict:
    count = len(ids)
    params = {
        "Ids": ",".join(ids),
        "StartIndex": 0,
        "Limit": len(ids),
        "EnableTotalRecordCount": "false",
        "Recursive": "true",
        "IncludeItemTypes": "Movie,Video,Episode",
        "Fields": "ProductionYear,Genres",
    }
    samples = []
    plans = []
    statements = []

    def capture(_conn, _cursor, sql, args, ctx, _many):
        if sql.lstrip().upper().startswith(("SELECT", "WITH", "/*")):
            statements.append((ctx.execution_options.get("lumora_operation"), sql, args))

    for repeat in range(6):
        statements.clear()
        event.listen(conn.sync_connection, "before_cursor_execute", capture)
        try:
            start = perf_counter()
            response = await client.get("/Users/viewer/Items", params=params)
            samples.append(round((perf_counter() - start) * 1000, 3))
        finally:
            event.remove(conn.sync_connection, "before_cursor_execute", capture)
        assert response.status_code == 200, response.status_code
        received = [item["Id"] for item in response.json()["Items"]]
        assert sorted(received) == sorted(ids), received
        for item in response.json()["Items"]:
            assert item["UserData"]["PlaybackPositionTicks"] == 245000000
        if repeat == 0:
            prefix = (
                "EXPLAIN (ANALYZE, BUFFERS) "
                if conn.dialect.name == "postgresql"
                else "EXPLAIN QUERY PLAN "
            )
            for operation, sql, args in statements:
                plan = await conn.exec_driver_sql(prefix + sql, args)
                plans.append(
                    {
                        "operation": operation,
                        "sql": sql,
                        "params": len(args),
                        "plan": [row[-1] for row in plan],
                    }
                )
    median = statistics.median(samples[1:])
    print(
        f"{count} 项，首次 {samples[0]} 毫秒，后五次中位数 {median} 毫秒，首次 {len(plans)} 条查询",
        flush=True,
    )
    return {"ms": samples, "median_ms": median, "queries": plans}


async def run(url: str, output: Path, size: int) -> None:
    engine = create_async_engine(url)
    try:
        async with engine.connect() as conn:
            if conn.dialect.name == "postgresql":
                schema = "windows_later_" + uuid4().hex
                await conn.exec_driver_sql(f"CREATE SCHEMA {schema}")
                await conn.exec_driver_sql(f"SET LOCAL search_path TO {schema}")
            await seed(conn, size)
            await duplicates(conn, size)
            ids = await prepare_progress(conn, size)
            app = FastAPI()
            app.state.settings = Settings(
                _env_file=None, environment="test", cache_backend="memory"
            )
            app.add_api_route(
                "/Users/{user_id}/Items", queries.user_items, response_model=EmbyItemsResponse
            )
            scope = MediaAccessScope(frozenset({"lib"}), physical_libraries=frozenset({"lib"}))

            async def session_dependency():
                async with AsyncSession(conn, join_transaction_mode="create_savepoint") as session:
                    session.info["access_request_library_ids"] = {
                        ("viewer", True, False, "custom"): scope
                    }
                    yield session

            app.dependency_overrides[queries.db_session] = session_dependency
            app.dependency_overrides[queries.current_user] = lambda: User(
                id="viewer",
                username="viewer",
                is_admin=False,
                library_access_mode="custom",
            )
            print(f"已创建 {size} 条混合媒体、版本索引及等量进度", flush=True)
            data = {"rows": size, "database": conn.dialect.name}
            async with AsyncClient(
                transport=ASGITransport(app=app), base_url="http://test"
            ) as client:
                for count in (1, 2, 30):
                    app.state.cache = CacheManager(app.state.settings)
                    data[str(count)] = await measure(conn, client, ids[:count])
            assert len(data["30"]["queries"]) <= len(data["2"]["queries"]) + 1
            output.parent.mkdir(exist_ok=True, parents=True)
            output.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
            await conn.rollback()
    finally:
        await engine.dispose()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--postgresql", action="store_true", help="使用独立 PostgreSQL 测试库")
    parser.add_argument("--size", type=int, default=1_000_000)
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    if options.size < 1000:
        parser.error("至少生成 1000 条媒体")
    with tempfile.TemporaryDirectory(prefix="lumora-later-") as root:
        database = (
            os.environ["LUMORA_TEST_POSTGRESQL_URL"]
            if options.postgresql
            else f"sqlite+aiosqlite:///{Path(root).as_posix()}/later.db"
        )
        asyncio.run(run(database, options.output, options.size))
