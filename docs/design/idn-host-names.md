# Design: internationalized host names

Status: **built** November 30, 2026, after the combined test (compatibility: an internationalized domain name).

## What the combined test found

A host name such as `bücher.example.com` has two forms:

- **Unicode**, as people type it: `bücher.example.com`.
- **ASCII** ("punycode"), as DNS, certificate authorities and browsers send it: `xn--bcher-kva.example.com`.

On Windows Server 2022, IIS refuses to start a site bound to the ASCII form ("The parameter is incorrect"), and serves requests for `xn--bcher-kva.example.com` from a binding to `bücher.example.com`. SSLense compared names as typed, so `issue --hosts bücher.example.com` never found the site's binding (SSL1003).

## Decisions

| Where | Form | Why |
|---|---|---|
| Inside SSLense: records, comparisons, ACME orders, DNS records, SNI | ASCII | What the CA, DNS and TLS use; one form to compare |
| Host names coming in (CLI, app, CSV, `watch`, HTTP.sys endpoints) | Converted to ASCII on entry (`DnsNames.Normalize`) | Users may type either form |
| Bindings read from IIS | Converted to ASCII when parsed (`IisService.ParseBindingInformation`) | Every binding SSLense reads passes through there |
| New HTTPS bindings written to IIS | Unicode (`IisService.HostBindingInformation`) | IIS refuses the ASCII form |
| Restoring a binding SSLense changed | IIS's own original text, unchanged | Already in the form IIS accepted |

The conversion uses .NET's `IdnMapping`. A wildcard keeps its `*.`; a name that is not valid is passed on unchanged, for the existing checks to report.

## Tests

- Names typed in Unicode, upper case, with a final dot or as a wildcard come out in ASCII; ASCII and invalid names are unchanged.
- Issuing `bücher.example.com` on a site bound to it orders, validates, binds and records the ASCII form.
- A binding to `bücher.example.com` is read as `xn--bcher-kva.example.com`, and a new binding for `xn--bcher-kva.example.com` is written as `bücher.example.com`.
