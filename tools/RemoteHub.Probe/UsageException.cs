namespace RemoteHub.Probe;

/// <summary>Falsche Aufrufparameter; führt zur Ausgabe der Hilfe.</summary>
public sealed class UsageException(string message) : Exception(message);
