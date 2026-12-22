FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/Ticket.Shared/Ticket.Shared.csproj src/Ticket.Shared/
COPY src/Ticket.Api/Ticket.Api.csproj src/Ticket.Api/
RUN dotnet restore src/Ticket.Api/Ticket.Api.csproj

COPY src/Ticket.Shared/ src/Ticket.Shared/
COPY src/Ticket.Api/ src/Ticket.Api/
RUN dotnet publish src/Ticket.Api/Ticket.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Ticket.Api.dll"]
