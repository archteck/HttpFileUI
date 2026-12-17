# HttpFileUI

> [!IMPORTANT]
> **HttpFileUI is now part of [DevToolsHub](https://github.com/archteck/DevToolsHub)**, as the *.http files* tool, and this repository is archived.
> The releases below still work, but new features and fixes only go to DevToolsHub. DevToolsHub reads your HttpFileUI settings the first time you open the tool.

Desktop app (Avalonia, .NET 11) to open, edit and send the requests in your `.http` files, the same files that Visual Studio, Rider and the VS Code REST Client use. Pick an environment from `http-client.env.json`, put the cursor on a request and press Ctrl+Enter: the response shows up next to it, with its status, time, size, headers and a pretty-printed, coloured body. No .http file yet? Make one from an OpenAPI description.

![A .http file made from an OpenAPI description, with the response of its first request](docs/images/main.png)

## What it does

- **Finds your .http files**: searches a folder (a repository, or a folder of repositories) for `.http` and `.rest` files, skipping `bin`, `obj`, `node_modules` and hidden folders. *File > Open* opens any other file, and *File > New* starts one.
- **Makes them from OpenAPI**: *File > New .http file from OpenAPI* takes a description (a file or a URL such as `https://localhost:5001/openapi/v1.json`; JSON or YAML; OpenAPI 2.0 to 3.2) and writes one request per operation: `@baseUrl` from the first server, path parameters as file variables, required query parameters and headers with sample values, the optional ones listed in a comment, `Authorization: Bearer {{token}}` (or the API key header) where the operation needs it, and a JSON body built from the schema or its examples. It's read with [Microsoft.OpenApi](https://github.com/microsoft/OpenAPI.NET), the library Kiota uses; references to other files or URLs are never fetched.
- **Edits them**: an editor with line numbers and colours for methods, URLs, headers, `{{variables}}`, `@variables`, comments, `# @name` lines and JSON or XML bodies, in the light and the dark theme. Saving keeps the file's line endings and BOM, and if another program changed the file since it was opened you're asked before it is overwritten.
- **Lists the requests**: each `###` block, with its method and its name (`# @name`), title (the text after `###`) or comment. Click one to jump to it; double-click to send it.
- **Sends them**: Ctrl+Enter (or F5, or *Send*) sends the request under the cursor; Esc cancels. The response panel has the body (JSON and XML pretty-printed and coloured), the headers, the request exactly as sent, and the variables it used with where each value came from. *Copy*, *Save body* and *Request > Copy as curl* are there too.

![The request as sent, with the secret hidden](docs/images/request.png)

## The .http format

HttpFileUI reads the format of Visual Studio, plus the bits of the REST Client and Rider that are common in the wild:

- Requests separated by `###`; `#` and `//` comments; `METHOD URL [HTTP/1.1|HTTP/2|HTTP/3]` (a URL alone means `GET`); `?`/`&` lines right after the URL continue the query string.
- Headers on the lines after the request line, then a blank line, then the body.
- `< ./file.json` sends a file as the body, `<@ ./file.json` does the same after replacing its variables.
- `# @name login` names a request; `# @no-redirect` stops it following redirects.
- Rider's response handler scripts (`> {% ... %}`) aren't run: the request is still sent, with a note.

### Variables

- **File variables**: `@HostAddress = https://localhost:5001`, used as `{{HostAddress}}`. They can use other variables, apply to the requests below them, and win over the environment.
- **Environments**: `http-client.env.json` in the `.http` file's folder or any folder above it, with `$shared` values for every environment. `http-client.env.json.user` (Visual Studio) and `http-client.private.env.json` (Rider) next to it hold your own values and win over the shared file. The environment picker is next to *Send*; the files are read again on every send.
- **Secrets**, as Visual Studio writes them in the environment file:
  - `{"provider": "AspnetUserSecrets", "secretName": "Bookstore:ApiKey"}` reads the project's user secrets (`dotnet user-secrets`): the project is the one in the environment file's folder or above it, with a `UserSecretsId`.
  - `{"provider": "Encrypted", "value": "..."}` decrypts a DPAPI value (Windows only, the user that encrypted it).
  - `AzureKeyVault` needs an Azure sign-in, which HttpFileUI doesn't do: you get a message saying so; put the value in `http-client.env.json.user` instead.
- **Dynamic variables**: `{{$guid}}`, `{{$randomInt min max}}`, `{{$timestamp [offset]}}`, `{{$datetime rfc1123|iso8601|"custom format" [offset]}}`, `{{$localDatetime ...}}`, `{{$processEnv NAME}}` and `{{$dotenv NAME}}` (from the nearest `.env` file). Offsets are a number and a unit: `ms`, `s`, `m`, `h`, `d`, `w`, `M`, `y` (e.g. `{{$datetime iso8601 -1 d}}`).
- **Request variables**: `{{login.response.body.$.token}}` takes a value from the last response of the request named `login` (send it first). Bodies take `*` (all of it), a JSONPath (`$.items[0].id`, `$['odd name']`) or an XPath (`/auth/token`); headers take a name: `{{login.response.headers.Location}}`. `request` instead of `response` reads what was sent.

An unknown variable stops the request and says which one and in which environment, instead of sending `{{...}}` to the server.

![The variables a request used and where each one came from](docs/images/variables.png)

## Secrets stay on your machine

- Values that come from secret providers are hidden (`••••••`) in the request view and the variables list. They are sent only in the request itself.
- Nothing is written to disk except your `.http` file when you save it, and the app's settings (`settings.json` in the app data folder: the folder, the last file, the environment name and the View options, never a value).
- Responses are kept in memory only, for request variables.
- *Copy as curl* has every value filled in, secrets included, because that is what makes it work: the status bar says so.

## Options

- *View > Follow redirects* (on by default) and *Timeout* (10 s to 5 min, 100 s by default).
- *View > Accept localhost certificates* accepts an untrusted certificate only from `localhost`, `*.localhost`, `127.0.0.1` and `::1`, for the ASP.NET development certificate when you haven't run `dotnet dev-certs https --trust`. Every other host is always checked.
- No cookies are kept between requests: each request sends only the headers in the file.

## Limits

- No GraphQL, multipart mixed bodies, prompt variables, client certificates or response history.
- Bodies over 20 MB are cut in the response view (*Save body* saves what was kept).

## Code

- `src/HttpFileUI.Core`: everything without UI (parser, environments, secrets, variables, sending, curl, the OpenAPI to .http generator, and the tokenizers behind the colours). It has no Avalonia dependency, so it can be reused elsewhere. Its only packages are Microsoft's `Microsoft.OpenApi` and `Microsoft.OpenApi.YamlReader`.
- `src/HttpFileUI`: the Avalonia app. The editor is [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit), from the Avalonia team.
- `src/HttpFileUIUpdater` and `external/AppKit`: the self-updater, shared with the other apps through [AppKit](https://github.com/archteck/AppKit), a git submodule.

## Install

Download the zip for your OS from [Releases](https://github.com/archteck/HttpFileUI/releases), unzip and run `HttpFileUI`. The builds are self-contained: no .NET runtime needed. *Help > Check for updates* updates it in place.

## Build

```bash
git clone --recurse-submodules https://github.com/archteck/HttpFileUI.git
cd HttpFileUI
dotnet test
dotnet run --project src/HttpFileUI
```

## Release

Set `<Version>` in `src/HttpFileUI/HttpFileUI.csproj`, then push a `v*` tag (e.g. `v1.0.0`). The release workflow builds Windows, Linux and macOS zips and publishes them, even if one OS fails.

## License

MIT, see [LICENSE](LICENSE).
