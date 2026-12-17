FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY global.json Directory.Build.props ./
COPY src/SupportFlow.Core/*.csproj src/SupportFlow.Core/
COPY src/SupportFlow.Infrastructure/*.csproj src/SupportFlow.Infrastructure/
COPY src/SupportFlow.Api/*.csproj src/SupportFlow.Api/
RUN dotnet restore src/SupportFlow.Api
COPY src/ src/
RUN dotnet publish src/SupportFlow.Api --no-restore -c Release -o /publish \
    -p:UseAppHost=false -p:DebugType=None -p:DebugSymbols=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
RUN mkdir /attachments && chown app:app /attachments
COPY --from=build /publish/ ./
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    Attachments__Directory=/attachments
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "SupportFlow.Api.dll"]
