using CodeBleach.Pilot;

namespace CodeBleach.Solutions;

internal static class SourceExclusions
{
    // Classify by path before reading bytes. Ordinary application source remains audited.
    public static string? Reason(string relative)
    {
        var path="/"+relative.ToLowerInvariant();
        var extension=Path.GetExtension(path);
        var name=Path.GetFileNameWithoutExtension(path);
        if (extension==".log" || extension is ".txt" or ".json" or ".jsonl" or ".xml" or ".csv" &&
            (path.Split('/').Any(segment=>segment is "log" or "logs") ||
             name=="log" || name.EndsWith("_log",StringComparison.Ordinal)))
            return "APPLICATION_LOG";
        if (extension is ".woff" or ".woff2" or ".ttf" or ".otf" or ".eot" or ".ttc")
            return "FONT";
        if (extension is ".pfx" or ".pem" or ".p12" or ".crt" or ".cer" or ".key" or ".p7b" or ".der" or ".csr" ||
            Path.GetFileName(path) is "setupcert.ps1" or "installcert.ps1")
            return "CERTIFICATE";
        if (extension is ".http" or ".rest") return "HTTP_REQUEST";
        if (extension is ".map" || path.EndsWith(".min.js",StringComparison.Ordinal) ||
            path.EndsWith(".bundle.js",StringComparison.Ordinal) || path.EndsWith(".min.css",StringComparison.Ordinal) ||
            path.EndsWith(".bundle.css",StringComparison.Ordinal)) return "COMPILED_ASSET";
        if (path.Contains("/wwwroot/") && path.Split('/').Any(s=>s is "vendor" or "vendors" or "lib" or "plugins")
            && extension is ".js" or ".mjs" or ".ts" or ".css" or ".scss" or ".less")
            return "VENDOR_ASSET";
        return Inventory.IsText(path) ? null : "OTHER_NON_SOURCE";
    }
}
