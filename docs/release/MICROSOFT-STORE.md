# Microsoft Store: owner checklist (Native Windows)

The owner does every step here; sessions only build the package. The Store signs the MSIX, so no certificate is bought.
The GitHub setup, zip and `install.ps1` stay as they are (signed through SignPath).

## Once

1. **Account.** Partner Center (partner.microsoft.com/dashboard) > sign up as an *individual* developer (free).
2. **Reserve the name.** Apps and games > New product > MSIX or PWA app > "Gantry Terminal" (or the name you choose).
3. **Product identity.** Product management > Product identity. Copy three values for the build session:
   - `Package/Identity/Name` → `-IdentityName`
   - `Package/Identity/Publisher` (starts `CN=`) → `-Publisher`
   - `Package/Properties/PublisherDisplayName` → `-PublisherDisplayName`

   They are not secret, but keep them out of the repo: pass them on the command line only.
4. **Privacy policy URL.** Required because the app connects to the network. Publish a short page (for example
   `PRIVACY.md` on the public repo, or a GitHub Pages page) saying: no telemetry, no accounts, data stays on the device
   (library, vault, settings); network traffic only goes to hosts the user connects to, plugin and update catalogues the
   user opts into. Paste its URL in Properties > Privacy policy.

## Each submission

1. **Package.** Make a Store build:
   `apps\windows\package-windows.ps1 -Msix -PublishDir <store publish> -IdentityName … -Publisher 'CN=…' -PublisherDisplayName …`
   It makes `Gantry-<version>-windows-x64.msixupload`. The version must be higher than the last one submitted.
2. **Packages page.** Upload the `.msixupload`. Device family: Desktop only. Minimum OS is in the package (Windows 10 1809).
3. **Properties.** Category: *Developer tools* (subcategory none) or *Utilities + tools*. Support contact: an e-mail or the
   GitHub issues URL. "Has its own privacy policy": yes, the URL above.
4. **Age rating.** Fill the IARC questionnaire: no violence, no user-to-user content shared through the app, no purchases,
   no location sharing. Expected result: 3+ / Everyone.
5. **Restricted capability.** The package asks for `runFullTrust` (every desktop app does). In "Submission options >
   Restricted capabilities" write: *"Desktop app (WinUI 3) packaged as MSIX; full trust is needed to run as a regular
   desktop program: terminals, SSH, RDP and local shells."*
6. **Store listing (English).** Description, short description, up to 10 features, keywords (ssh, rdp, vnc, terminal,
   remote desktop). **Screenshots:** at least 1, PNG, 1366×768 or larger (1920×1080 recommended), light theme, with
   lab hosts only (no real names, IPs or credentials). App icon/logos come from the package.
7. **Pricing and availability.** Free; markets: all; visibility: public (or private for a first trial).
8. **Submit.** Certification usually takes 1–3 days. Fix anything it reports, then a new package with a higher version.

## After release

- Updates reach Store users through the Store only; the Store build has no Check for Updates.
- Store and setup installs can sit on one PC side by side; they keep separate data (the Store copy's `%APPDATA%` is
  private to its package). Users moving from the setup install copy `%APPDATA%\Gantry` across or export/import the library.
