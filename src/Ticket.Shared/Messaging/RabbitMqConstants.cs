namespace Ticket.Shared.Messaging;

public static class RabbitMqConstants
{
    public const string ExchangeName = "ticketing.exchange";
    public const string BookingQueue = "booking.requests";
    public const string BookingRoutingKey = "booking.requested";

    public const string DeadLetterExchange = "ticketing.dlx";
    public const string DeadLetterQueue = "booking.requests.dlq";
    public const string DeadLetterRoutingKey = "booking.requested.dlq";
}
