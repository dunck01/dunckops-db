namespace DunckOps.Application.Common.Helpers;

// Endpoint rules for the non-S3 destinations, shared by validation (Application) and the object stores (Infrastructure).
public static class StorageEndpoints
{
    // Empty endpoint: public Azure cloud. Otherwise an http(s) blob service endpoint (sovereign clouds, Azurite).
    public static Uri AzureServiceUri(string? endpoint, string account)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(account ?? "", @"\A[a-z0-9]{3,24}\z"))
                throw new ArgumentException(LocalizedText.Select("Nome da conta Azure inválido.", "Invalid Azure account name."));
            return new Uri($"https://{account}.blob.core.windows.net");
        }
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException(LocalizedText.Select("Endpoint Azure inválido.", "Invalid Azure endpoint."));
        return uri;
    }

    public static (string Host, int Port) SftpEndpoint(string? endpoint)
    {
        var value = endpoint?.Trim() ?? "";
        if (value.StartsWith("sftp://", StringComparison.OrdinalIgnoreCase)) value = value[7..];
        value = value.TrimEnd('/');
        var port = 22;
        var colon = value.LastIndexOf(':');
        if (colon > 0 && !value.EndsWith(']') && value.IndexOf(':') == colon && int.TryParse(value[(colon + 1)..], out var parsed))
        { port = parsed; value = value[..colon]; }
        else if (value.StartsWith('[') && value.Contains("]:") && int.TryParse(value[(value.IndexOf("]:") + 2)..], out var bracketed))
        { port = bracketed; value = value[..(value.IndexOf("]:") + 1)]; }
        value = value.Trim('[', ']');
        if (value.Length is 0 or > 255 || port is < 1 or > 65535 || Uri.CheckHostName(value) == UriHostNameType.Unknown)
            throw new ArgumentException(LocalizedText.Select("Endpoint SFTP inválido. Use host ou host:porta.", "Invalid SFTP endpoint. Use host or host:port."));
        return (value, port);
    }

    public static bool ValidHostKeyFingerprint(string? value) =>
        value != null && System.Text.RegularExpressions.Regex.IsMatch(value, @"\ASHA256:[A-Za-z0-9+/]{43}\z");
}
