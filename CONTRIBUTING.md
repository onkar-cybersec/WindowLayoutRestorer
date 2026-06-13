# Contributing

Thank you for checking out this project.

## Development Setup

1. Use Windows.
2. Install .NET Framework build tools or Visual Studio Build Tools.
3. Clone the repository.
4. Run:

```powershell
.\build.ps1
```

## Pull Request Guidelines

- Keep changes focused and easy to review.
- Do not commit generated binaries from `bin/`.
- Test sleep/wake and monitor reconnect behavior before opening a pull request.
- Update `README.md` when behavior or settings change.
- Update `CHANGELOG.md` for user-visible changes.

## Code Style

- Keep the app dependency-light.
- Prefer clear, defensive Windows API handling.
- Avoid network features unless there is a strong reason.
- Logging should help troubleshooting but must not interrupt restore behavior.
