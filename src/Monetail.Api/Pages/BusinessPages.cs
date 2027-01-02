namespace Monetail.Api.Pages;

internal static class BusinessPages
{
    internal static void MapBusinessPages(this WebApplication app)
    {
        void Map(string path, string file, string media)
        {
            app.MapGet(path, () => Results.Content(Read(file), media + "; charset=utf-8")).AllowAnonymous();
        }
        Map("/ledger-invitation", "LedgerInvitation.html", "text/html");
        Map("/ledger-invitation.js", "LedgerInvitation.js", "text/javascript");
        Map("/records", "RecordHome.html", "text/html");
        Map("/records/ledgers", "RecordHome.html", "text/html");
        Map("/records/ledgers/new", "RecordHome.html", "text/html");
        Map("/records/home.js", "RecordHome.js", "text/javascript");
        Map("/receipts/detail", "ReceiptNew.html", "text/html");
        Map("/receipts/new", "ReceiptNew.html", "text/html");
        Map("/business-http.js", "BusinessHttp.js", "text/javascript");
        Map("/receipt-new.js", "ReceiptNew.js", "text/javascript");
        Map("/receipt-form-fields.js", "ReceiptFormFields.js", "text/javascript");
        Map("/transfers/new", "TransferEditor.html", "text/html");
        Map("/transfers/detail", "TransferEditor.html", "text/html");
        Map("/transfer-editor.js", "TransferEditor.js", "text/javascript");
        Map("/transfer-form-fields.js", "TransferFormFields.js", "text/javascript");
    }

    private static string Read(string file)
    {
        using var stream = typeof(BusinessPages).Assembly.GetManifestResourceStream("Monetail.Api.Pages." + file)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
