# SMTP configuration for customer portal invitations

SmartStock sends a customer portal invitation only after the Identity account has been created and linked successfully. The account stays locked until the recipient accepts the single-use invitation and sets a password. Links expire after 30 minutes.

## Configuration

Do not put SMTP credentials in source control or appsettings.json. Use ASP.NET Core User Secrets locally and environment variables in hosting.

PowerShell (run from the repository root):

```powershell
dotnet user-secrets set "Smtp:Host" "smtp.example.com" --project .\AIMS.Web.Ui\AIMS.Web.Ui.csproj
dotnet user-secrets set "Smtp:Port" "587" --project .\AIMS.Web.Ui\AIMS.Web.Ui.csproj
dotnet user-secrets set "Smtp:Username" "your-smtp-user" --project .\AIMS.Web.Ui\AIMS.Web.Ui.csproj
dotnet user-secrets set "Smtp:Password" "your-smtp-password" --project .\AIMS.Web.Ui\AIMS.Web.Ui.csproj
dotnet user-secrets set "Smtp:FromAddress" "no-reply@example.com" --project .\AIMS.Web.Ui\AIMS.Web.Ui.csproj
dotnet user-secrets set "Smtp:FromName" "SmartStock" --project .\AIMS.Web.Ui\AIMS.Web.Ui.csproj
dotnet user-secrets set "Smtp:EnableSsl" "true" --project .\AIMS.Web.Ui\AIMS.Web.Ui.csproj
```

Equivalent environment variables:

- Smtp__Host
- Smtp__Port
- Smtp__Username
- Smtp__Password
- Smtp__FromAddress
- Smtp__FromName
- Smtp__EnableSsl

The application attempts delivery up to three times. Success/failure is shown to the Owner/Manager creating or resending the invite; recipient addresses and invitation URLs are never written to logs. If SMTP is not configured or delivery fails, the page retains the manual one-time link so the invitation is not silently lost.

For production, use a provider-authorized account, TLS on the provider's submission port, a verified sender address, and secret storage supplied by the hosting platform. Do not share an invitation link in a public ticket or chat.