FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
WORKDIR /source
COPY Directory.Packages.props ./
COPY src/Directory.Build.targets src/
COPY src/Monetail.Api/Monetail.Api.csproj src/Monetail.Api/
COPY src/Monetail.Authentication/Monetail.Authentication.csproj src/Monetail.Authentication/
COPY src/Monetail.Domain/Monetail.Domain.csproj src/Monetail.Domain/
RUN dotnet restore src/Monetail.Api/Monetail.Api.csproj -p:Configuration=Release
COPY src/Monetail.Api/ src/Monetail.Api/
COPY src/Monetail.Authentication/ src/Monetail.Authentication/
COPY src/Monetail.Domain/ src/Monetail.Domain/
RUN dotnet publish src/Monetail.Api/Monetail.Api.csproj \
    --configuration Release --no-restore --output /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute AS final
WORKDIR /app
COPY --from=build --chown=app:app /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080
ENV TZ=Etc/UTC
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Monetail.Api.dll"]
