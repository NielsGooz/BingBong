FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY engine/BingBong.Engine.csproj engine/
RUN dotnet restore engine
COPY engine engine
RUN dotnet publish engine -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg curl && rm -rf /var/lib/apt/lists/*
RUN mkdir /data /library && chown app /data /library
COPY --from=build /app /app
USER app
ENTRYPOINT ["dotnet", "/app/BingBong.Engine.dll"]
