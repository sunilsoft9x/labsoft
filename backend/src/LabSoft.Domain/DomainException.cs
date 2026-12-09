namespace LabSoft.Domain;

public sealed class DomainException(string message) : Exception(message);
