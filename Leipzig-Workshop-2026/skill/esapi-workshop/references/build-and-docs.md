# Traceable builds and documentation

## Check builds (libraries only)

- Compile every single-file script as a **library** with the same language level (C# 5) and references as Eclipse, into a local build folder (not a network share). This catches typos before anyone opens Eclipse.
- A successful build is not a test.

## EXE builds (standalone)

Fresh, unsigned EXEs without identity are often flagged by endpoint protection. Build them reproducibly:

1. **One checked-in build script** (e.g. `build.ps1`), never ad-hoc `csc` in a shell.
2. **Program identity** from one version file (`versionInfo.json`: product, company, version, description) → `AssemblyTitle/Product/Company/Version`.
3. x64, .NET Framework 4.8, `app.config` with `supportedRuntime v4.8`.
4. Build in a fresh local folder with a timestamp; keep a build log.
5. **Manifest** (`build-manifest.json`): when, compiler, reference versions, every output file with size and SHA-256, statement that no credentials are embedded.
6. Do not ship ESAPI DLLs; they come from the Eclipse installation at runtime.

If antivirus still flags the EXE: stop, do not start or copy it, keep it as evidence, involve IT (signing or exception). Never rename, pack, self-sign or add your own exclusion.

## Documentation duties (per script)

- **README:** what it shows; read or write; entry points; what a test case must contain (plan with dose, body type `EXTERNAL`, target type `PTV`, …); core code excerpt; **verification table** with what was run, how, result – and what was *not* verified.
- **CHANGELOG:** one entry per change with date and the verification status ("compiled, not run natively").
- **Version:** bump for every delivered build; the version is part of the approval identity.
- Wording: never "validated" or "clinically tested" for demo code.
