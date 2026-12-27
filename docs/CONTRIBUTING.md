[← Open Download Manager](../README.md)

# Contributing

Issues and pull requests are welcome.

- Work happens on the `dev` branch. Open pull requests against `dev`.
- `dev` is merged into `main` with a pull request when a set of changes is ready and stable.
  Every pull request into `main` builds the installer and zips as downloadable artifacts, to try
  before merging.
- A merge into `main` with a new version publishes a release automatically. Set the version in
  all four places at once with `node scripts/version.mjs 0.2.0`.
- Run `cargo test` in `core` and `npm test` before sending a change. Changes to the messages in
  [`native-host/PROTOCOL.md`](../native-host/PROTOCOL.md) need matching changes in `odm-core/src/protocol.rs` and the extension.
- Tests use a local test server and generated files; please don't add links to copyrighted videos.

How to build and test the app: [Build from source](building.md).
