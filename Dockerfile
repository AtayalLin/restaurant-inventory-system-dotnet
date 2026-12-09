# ---------------------------------------------------------------------------
# 餐飲進銷存 API＋前端的容器映像（階段 4）
# 三階段建置：
#   1. Node：建置 Vue 前端（frontend/ → wwwroot）
#   2. .NET SDK：編譯與發佈 API（前端已建好，關閉 MSBuild 的前端建置）
#   3. ASP.NET 執行環境：只放發佈結果，映像較小
# 用法見 README「一鍵啟動（Docker）」：docker compose --profile app up -d --build
# 健康檢查端點是 GET /health（執行環境映像沒有 curl，由外部平台或負載平衡器呼叫）
# ---------------------------------------------------------------------------
FROM node:24-alpine AS frontend
WORKDIR /src/frontend
# 先只複製套件清單安裝套件：前端程式碼改動時不必重新下載套件（Docker 的層快取）
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/InventoryApi/InventoryApi.csproj src/InventoryApi/
RUN dotnet restore src/InventoryApi/InventoryApi.csproj
COPY src/InventoryApi/ src/InventoryApi/
COPY --from=frontend /src/src/InventoryApi/wwwroot/ src/InventoryApi/wwwroot/
RUN dotnet publish src/InventoryApi/InventoryApi.csproj -c Release -o /app --no-restore -p:BuildFrontend=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
# 以非 root 使用者執行（官方映像內建的 app 使用者）
USER $APP_UID
ENTRYPOINT ["dotnet", "InventoryApi.dll"]
