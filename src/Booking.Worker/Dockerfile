FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/Ticket.Shared/Ticket.Shared.csproj src/Ticket.Shared/
COPY src/Booking.Worker/Booking.Worker.csproj src/Booking.Worker/
RUN dotnet restore src/Booking.Worker/Booking.Worker.csproj

COPY src/Ticket.Shared/ src/Ticket.Shared/
COPY src/Booking.Worker/ src/Booking.Worker/
RUN dotnet publish src/Booking.Worker/Booking.Worker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Booking.Worker.dll"]
