# PHI Scrubber

A small Windows desktop program that removes patient information (PHI) from text, screenshots and files **before** you give them to someone else, for example an AI assistant. It can also turn the placeholders in a reply back into the real values, on your own PC only, so you can read what the reply is about.

Nothing leaves your PC. It keeps no log and never uses the internet.

It finds MRNs, dates of birth, phone and fax numbers, SSNs, emails, street addresses, ZIP codes, member and policy IDs, Rx numbers and account numbers.

- IDs become a labeled placeholder, for example `[MRN tok_xxxxxxxxxxxxxxxx]`. The same ID always gets the same placeholder.
- Other items are removed, for example `[DOB removed]` or `[PHONE removed]`.
- **Names are not found automatically.** You mark each name yourself.

> Placeholders are keyed codes, not true de-identification. Always check the clean result before you share it.

## Requirements

- Windows 10 or 11.
- The .NET Framework 4.8.1 version needs nothing else. The .NET 8 version is a larger spare copy that works the same way.
- A secret key file at `%USERPROFILE%\.phi\phi_hmac.key`. If it is missing, the program tells you and will not make placeholders. To make one, save 32 random bytes to that file, for example with PowerShell:

      New-Item -ItemType Directory -Force "$env:USERPROFILE\.phi" | Out-Null
      $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
      [IO.File]::WriteAllBytes("$env:USERPROFILE\.phi\phi_hmac.key", $b)

  Keep this file private and back it up: placeholders made with a different key will not match.

## Build

Needs the .NET 8 SDK.

    dotnet build src/PhiScrubber.net481/PhiScrubber.net481.csproj -c Release   # .NET Framework 4.8.1 version
    dotnet publish src/PhiScrubber/PhiScrubber.csproj -c Release               # .NET 8 single-file version

Then run `PHI-Scrubber.exe` from the output folder.

## Tests

    dotnet run --project tests/Tests/Tests.csproj -c Release

## Optional reference file

Some spreadsheet scrubbing can use a reference workbook of item names. Set the environment variable `PHI_REFERENCE_XLSX` to its path, or put it at `%USERPROFILE%\.phi\reference.xlsx`.

## Your data stays on your computer

The program writes files only when you ask it to, as new copies with `_scrubbed` in the name. Never commit real patient data or your key file.

## License

Copyright (C) 2026 the PHI Scrubber authors.

This project is free software, released under the GNU General Public License v3.0 or later. You may use, copy, change and share it. If you share a changed version, it must also be released under the GPL with its source. See [LICENSE](LICENSE) for the full terms.

Maintained by the PHI Scrubber authors.
