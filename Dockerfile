# ---------------------------------------------------------------------------
# 餐飲進銷存 API＋前端（wwwroot）的容器映像（階段 4）
# 兩階段建置：SDK 映像編譯與發佈，執行時只用較小的 ASP.NET 執行環境映像
# 用法見 README「一鍵啟動（Docker）」：docker compose --profile app up -d --build
# 健康檢查端點是 GET /health（執行環境映像沒有 curl，由外部平台或負載平衡器呼叫）
# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# 先只複製專案檔還原套件：程式碼改動時不必重新下載套件（Docker 的層快取）
COPY src/InventoryApi/InventoryApi.csproj src/InventoryApi/
RUN dotnet restore src/InventoryApi/InventoryApi.csproj
COPY src/InventoryApi/ src/InventoryApi/
RUN dotnet publish src/InventoryApi/InventoryApi.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
# 以非 root 使用者執行（官方映像內建的 app 使用者）
USER $APP_UID
ENTRYPOINT ["dotnet", "InventoryApi.dll"]
