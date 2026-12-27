namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>
/// Marks an options property whose value is a secret (token, password, key, connection string, personal data).
/// Secrets live only in <c>appsettings.{Environment}.Local.json</c> or the environment (ARCHITECTURE §4, SECURITY):
/// the templates list every marked key, the configuration report masks it, and the log sink never prints it.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SecretAttribute : Attribute
{
}
