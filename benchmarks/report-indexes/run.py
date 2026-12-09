"""
PR 2-7 報表查詢的效能量測：執行 02-queries.sql，整理每一段查詢的邏輯讀取次數、CPU 時間與執行計畫。

用法（在 repo 根目錄，SQL Server 容器 inventory-mssql 已啟動、InventoryDb_Bench 已灌好資料）：
    python -X utf8 benchmarks/report-indexes/run.py    # 密碼從 .env 的 DB_PASSWORD 讀取（-X utf8：中文輸出不會變成亂碼）
    python -X utf8 benchmarks/report-indexes/run.py > before.md

指標說明：
- 邏輯讀取（logical reads）：SQL Server 讀了幾個 8KB 的資料頁（不論是否已在記憶體）。
  與機器快慢、資料是否已快取無關，是比較索引效果最穩定的指標
- CPU 時間：只計算「執行」的 CPU 時間（不含編譯）；同一台機器上前後比較才有意義。
  整份腳本會執行兩次、取第二次的結果：第一次可能包含 SQL Server 自動建立統計資訊的時間（例如剛加完索引）
- 執行計畫：Table Scan／Clustered Index Scan＝掃描整張表；Index Seek＝依索引直接找到需要的範圍
"""
import os
import pathlib
import re
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
SQL_FILE = pathlib.Path(__file__).with_name("02-queries.sql")


def read_password() -> str:
    if os.environ.get("DB_PASSWORD"):
        return os.environ["DB_PASSWORD"]
    for line in (ROOT / ".env").read_text(encoding="utf-8").splitlines():
        if line.startswith("DB_PASSWORD="):
            return line.split("=", 1)[1].strip().strip("\"'")   # 允許 .env 的值加上引號
    sys.exit("找不到 DB_PASSWORD（.env 或環境變數）")


def run_queries(password: str) -> str:
    subprocess.run(["docker", "cp", str(SQL_FILE), "inventory-mssql:/tmp/02-queries.sql"], check=True)
    # 密碼以環境變數 SQLCMDPASSWORD 傳進容器（-e 只寫名稱，值從這個程序的環境變數帶入），
    # 不放在命令列參數：命令列會出現在程序清單（ps、docker top）裡
    result = subprocess.run(
        ["docker", "exec", "-e", "SQLCMDPASSWORD", "inventory-mssql", "/opt/mssql-tools18/bin/sqlcmd",
         "-S", "localhost", "-U", "sa", "-C", "-I", "-d", "InventoryDb_Bench", "-f", "65001", "-y", "0",
         "-i", "/tmp/02-queries.sql"],
        capture_output=True, text=True, encoding="utf-8",
        env={**os.environ, "MSYS_NO_PATHCONV": "1", "SQLCMDPASSWORD": password})
    if result.returncode != 0:
        sys.exit(result.stdout + result.stderr)
    return result.stdout


def summarize(block: str) -> tuple[int, int, list[str]]:
    reads = sum(int(n) for n in re.findall(r"logical reads (\d+)", block))
    # 只取「SQL Server Execution Times」的 CPU 時間，不含「parse and compile time」（編譯時間）
    cpu = [int(n) for n in re.findall(r"SQL Server Execution Times:\s*CPU time = (\d+) ms", block)]
    cpu_ms = max(cpu) if cpu else 0
    # 執行計畫中「存取資料表」的運算子：PhysicalOp 與使用的索引
    ops = []
    for relop in re.findall(r"<RelOp [^>]*>.*?(?=<RelOp |</RelOp>)", block, re.S):
        op = re.search(r'PhysicalOp="([^"]+)"', relop).group(1)
        # Key Lookup（從非叢集索引回到資料表逐筆讀取）在計畫裡的 PhysicalOp 是 Clustered Index Seek，
        # 要看 <IndexScan Lookup="1"> 才分得出來；INCLUDE 要消除的就是它，所以獨立標示
        if re.search(r'<IndexScan [^>]*Lookup="1"', relop):
            op = "Key Lookup"
        obj = re.search(r'<Object [^>]*Table="\[([^\]]+)\]"(?: [^>]*Index="\[([^\]]+)\]")?', relop)
        if obj and ("Scan" in op or "Seek" in op or "Lookup" in op):
            ops.append(f"{obj.group(1)}：{op}" + (f"（{obj.group(2)}）" if obj.group(2) else ""))
    return reads, cpu_ms, sorted(set(ops))


def main() -> None:
    password = read_password()
    run_queries(password)              # 第一次：暖機（資料頁讀進記憶體、自動建立統計資訊）
    output = run_queries(password)     # 第二次：正式量測
    blocks = re.split(r"^### ", output, flags=re.M)[1:]
    print("| 查詢 | 邏輯讀取 | CPU (ms) | 執行計畫（存取資料表的方式） |")
    print("|---|---:|---:|---|")
    for block in blocks:
        title = block.splitlines()[0].strip()
        if title == "END":
            break
        reads, cpu_ms, ops = summarize(block)
        print(f"| {title} | {reads:,} | {cpu_ms} | {'<br>'.join(ops)} |")


if __name__ == "__main__":
    main()
