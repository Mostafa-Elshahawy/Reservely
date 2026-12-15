namespace Reservely.Messaging;

public sealed record Delivery(string ConsumerName, string Route, byte[] Payload, IReadOnlyDictionary<string, string> Headers);
public enum DeliveryDecision { LeaveUnacked, Ack, RejectToDeadLetter }
public enum InboxResult { Applied, Duplicate, Conflict }
