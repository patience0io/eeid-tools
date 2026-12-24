# Third-party notices

The app includes the libraries below. Their licenses apply to them.

- Microsoft.Identity.Client (MSAL.NET) 4.93.0, for signing in to your tenant
  <https://github.com/AzureAD/microsoft-authentication-library-for-dotnet>
- Microsoft.IdentityModel.Abstractions 8.14.0, which MSAL.NET needs
  <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet>

Both use this license:

```text
MIT License

Copyright (c) Microsoft Corporation

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

The Windows installer and portable ZIP include the .NET 10 runtime and Windows Desktop runtime. See the licenses and notices from the selected Microsoft runtime packs in the `licenses` folder beside EeidTools.exe.

Setup is built with [Inno Setup](https://jrsoftware.org/isinfo.php) by Jordan Russell and Martijn Laan. PowerShell and the Microsoft Graph PowerShell modules are installed separately.
