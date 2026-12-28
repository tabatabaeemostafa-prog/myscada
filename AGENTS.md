# SCADA Project Instructions

## Architecture
- Keep protocol drivers isolated from business logic.
- UI must never connect directly to PLCs.
- Device failures must not crash the whole application.
- All external communication requires timeout handling.
- Retry must be bounded and observable.
- Commands that write to industrial devices require authorization and audit logging.

## Development Rules
- Do not change public contracts without documenting the change.
- Do not mix refactoring with feature implementation.
- Do not add dependencies without explaining the reason.
- Do not edit generated files directly.
- Keep changes limited to the current task.
- Do not bypass safety interlocks with AI-generated code.

## Verification
Use the .NET commands for verification:
- dotnet restore
- dotnet build --configuration Release --no-restore
- dotnet test --configuration Release --no-build

If analyzers or formatting are configured, also run the repository-approved format and analyzer checks. Do not invent a second build system without documenting the reason.

## Completion Criteria
- Relevant tests exist.
- Failure paths are tested.
- Logs and metrics are adequate.
- Type-check, lint, and tests pass.
- Security impact is reviewed.
- Changed files are reported.
