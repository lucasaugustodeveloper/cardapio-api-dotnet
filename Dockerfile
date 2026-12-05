# Build and publish with the .NET 10 SDK, then run on the smaller ASP.NET runtime image.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Cardapio.sln ./
COPY src/Cardapio.Api/Cardapio.Api.csproj src/Cardapio.Api/
COPY src/Cardapio.Application/Cardapio.Application.csproj src/Cardapio.Application/
COPY src/Cardapio.Domain/Cardapio.Domain.csproj src/Cardapio.Domain/
COPY src/Cardapio.Infrastructure/Cardapio.Infrastructure.csproj src/Cardapio.Infrastructure/
COPY src/Cardapio.Infrastructure.PostgreSql/Cardapio.Infrastructure.PostgreSql.csproj src/Cardapio.Infrastructure.PostgreSql/
RUN dotnet restore src/Cardapio.Api/Cardapio.Api.csproj

COPY src/ src/
RUN dotnet publish src/Cardapio.Api/Cardapio.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=
ENV PORT=8080
EXPOSE 8080

COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Cardapio.Api.dll"]
