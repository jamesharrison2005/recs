FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Recs.slnx ./
COPY src/Recs.Domain/Recs.Domain.csproj src/Recs.Domain/
COPY src/Recs.Application/Recs.Application.csproj src/Recs.Application/
COPY src/Recs.Infrastructure/Recs.Infrastructure.csproj src/Recs.Infrastructure/
COPY src/Recs.ML/Recs.ML.csproj src/Recs.ML/
COPY src/Recs.Api/Recs.Api.csproj src/Recs.Api/

RUN dotnet restore src/Recs.Api/Recs.Api.csproj

COPY src/ src/
RUN dotnet publish src/Recs.Api/Recs.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "Recs.Api.dll"]
