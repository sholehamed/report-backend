namespace Application.Common.Interfaces;

// Requests carrying SQL or other sensitive payloads must not be logged by generic behaviours.
public interface ISensitiveRequest { }
