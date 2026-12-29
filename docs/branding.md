# Branding

![Choosing what to brand: a modern theme for one app, or company branding, which is set up in Entra.](images/branding.png)

There are two designs, and most tenants need both:

| | Company branding | Modern theme |
| --- | --- | --- |
| Covers | The whole tenant | One app |
| Status | Generally available | Microsoft preview, off by default |
| Looks | The classic page | Light and dark modes, a full color palette, a larger logo |
| Where you change it | The Entra admin center | This app creates and assigns it. You edit it in Entra |

**Set up company branding even if you use modern themes.** Customers see it wherever modern themes don't apply yet, such as federated sign-in. Entra has a [full editor](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-customize-branding-customers) for it, so this app only shows whether it's there and keeps a copy in [snapshots](configuration.md).

The **Branding** page tags every design as **Legacy UX** or **Modern UX**. **UX not verified** means that Graph didn't say. The tag describes the design, not what customers see right now.

## Turn on the modern sign-in

The banner on the page explains the [preview](https://learn.microsoft.com/en-us/entra/external-id/modern-authentication-experience) and shows whether it's on. **Turn on preview** changes sign-in for **every app and user flow** in the tenant, including apps without a theme. Federated sign-in isn't supported. Try it in a test tenant first.

- The switch uses a setting that Microsoft doesn't document (`isFluentBrandingEnabled` in Graph beta), the same one the Entra admin center uses. Graph only shows it to an app with a very broad permission. Until then the app says that it can't see the setting, and offers **Allow and check** or a link to Entra.
- It needs Organization.ReadWrite.All and Directory.AccessAsUser.All. With the second one, the app can do anything you can do in the directory, also in later sessions. The app asks for them only when you use the switch, or tick the preview in a [reset](configuration.md#reset-a-tenant). If you rarely change the preview, use Entra instead.

## Create a modern theme

Choose one of seven styles: **Modern waves**, **Minimal**, **Architectural**, **Editorial**, **Mid-century**, **Nature** or **Modern dark**. The sign-in box follows your colors in every style. Every background has a light and a dark version, except Modern dark, which stays dark.

1. Choose **Create a theme → Modern theme**, pick a style, and keep it as designed or [make it your own](#use-your-own-brand).
2. Enter the organization name and any help, privacy and terms pages. Links must start with `https://`.
3. Choose **Preview full page** to see it in your browser. The sign-in box there is a stand-in.
4. Pick one test app, review the settings and choose **Create theme**.
5. Choose **Assign to** your app, or do it later. Nothing uses the theme until you assign it.

## See which apps use a theme

Select a theme on the Branding page. **Apps using this theme** lists them, and **Assign to an app** adds another. You can also start from the [app](apps.md#change-the-theme). An app can have one theme, and several apps can share one.

Reading and assigning use a Graph preview that Microsoft doesn't document yet. When it isn't available, use Entra: **Entra ID → Custom branding → Branding themes → Themes**, open the theme, and set **Apply theme to** under **Basics**.

## Good to know about themes

A new theme can take a minute or two to be recognized. If Graph still can't find it, wait and choose **Try again**. A tenant can have five themes. If Graph refuses a file, the app names it, and the theme keeps the rest.

**Save template files** writes the images, `styling.json`, `sign-in-page.html` and your brand settings to a folder. You can upload them in Entra yourself: images under **Assets**, and `styling.json` under **Styling → Advanced**. Choose **Save** there, then **Apply**.

Creating a theme needs Application.Read.All, OrganizationalBranding.ReadWrite.All and the Organizational Branding Administrator role. Assigning it needs EventListener.ReadWrite.All, and the Application Administrator role too.

### Use your own images

| Image | What to use | If you leave it out |
| --- | --- | --- |
| Background | A photo of at least 1280 × 720. 1920 × 1080 or larger looks best | The style's background |
| Dark background | A darker or evening version | The style's dark background, or your light photo dimmed |
| Logo | A PNG with a transparent background | A plain lock icon |
| Dark logo | A white or light version | Your logo on a plate that keeps it visible |
| Square logo | A simple mark | Your logo, or the lock icon |

Photos are cropped to 16:9 and compressed to fit Entra's limits. The sign-in box covers the middle, so keep faces and text near the edges. Check that you may use a photo on a public page.

### Add the full page

Without a custom domain, customers see the styled sign-in box, the background, the logo and the footer links. With one, you can also use your own page around the box, with a welcome text, safety tips and help links.

1. [Set up a custom domain](custom-domain.md).
2. Upload `sign-in-page.html` under the theme's **Custom HTML** and choose **Apply**. Entra hosts the page.
3. Point the test app at the custom domain and sign in through it.

The page loads nothing from other sites. Entra accepts at most 25 KB, so it carries a smaller, softer copy of the background. Keep `<div id="sisuBox"></div>` empty. The page is in English, so translate it for each language you add.

## Use your own brand

**Match with AI**

1. Enter the organization name. A website, the audience and a tone are optional.
2. Choose **Copy prompt**, and paste it into the assistant your organization allows, together with a logo or a screenshot. Share only public material. The app doesn't contact any AI service.
3. Paste the whole reply back. It holds five colors, a few short texts and any public help, privacy and terms pages.
4. Check the colors and open every link, then choose **Use this design**.

**Edit myself** opens the same values as a short text file, which you can also save and open again.

The app builds the whole palette from the five colors. If text would be hard to read, it adjusts a color and tells you. Texts with links or markup in them are replaced with the standard ones.
