# Contributing to SharpS3

First off, thank you for considering contributing to `SharpS3`! It's people like you who make the open-source community such an amazing place to learn, inspire, and create.

## Getting Started

To contribute to this project, you will need:

- [.NET SDK 10.0](https://dotnet.microsoft.com/download/dotnet/10.0) or later.
- A C# IDE (e.g., Visual Studio 2026 or VS Code).

### Clone the Repository

It is recommended to create a fork of the repository (fork button in GitHub) and clone your fork. Alternatively, you can clone the main repository directly:

```bash
git clone https://github.com/danielklecha/SharpS3.git
cd SharpS3
```

## Repository Structure

The solution is divided into the following projects:

- **[`SharpS3`](https://github.com/danielklecha/SharpS3/tree/main/SharpS3)**: The core Amazon S3 protocol library, containing client (`ISharpS3Client`) and server (`ISharpS3Server`) implementations, request dispatcher (`S3RequestDispatcher`), storage backends (`IS3StorageBackend`), models, and protocol serialization (targets `netstandard2.0` and `net10.0`).
- **[`SharpS3.Generators`](https://github.com/danielklecha/SharpS3/tree/main/SharpS3.Generators)**: Roslyn incremental source generators (`IIncrementalGenerator`) that produce compile-time XML serialization and deserialization routines, ensuring zero-reflection NativeAOT and trimming compatibility (targets `netstandard2.0`).
- **[`SharpS3.Generators.Tests.Unit`](https://github.com/danielklecha/SharpS3/tree/main/SharpS3.Generators.Tests.Unit)**: Unit tests for verifying source generator output and behavior.
- **[`SharpS3.Tests.Unit`](https://github.com/danielklecha/SharpS3/tree/main/SharpS3.Tests.Unit)** & **[`SharpS3.Tests.Integration`](https://github.com/danielklecha/SharpS3/tree/main/SharpS3.Tests.Integration)**: Comprehensive test suites for protocol serialization, SigV4 authentication, storage backends, and end-to-end client/server workflows.

### Key Encoding Architecture (`SharpS3.Protocol`)

SharpS3 uses a centralized **Key Encoding Service** (`IKeyEncodingService`) to handle all object key encoding/decoding between the wire format and internal representation. This centralizes the logic for:

- **Client-side encoding**: Per-segment percent-encoding (`EncodeKeyForWire`)
- **Server-side decoding**: Single-decode from transport layer (`DecodeKeyFromTransport`) — ASP.NET Core/Kestrel already fully decodes the path except `%2F`
- **Copy source headers**: Decoding copy-source keys (`DecodeCopySourceKey`)
- **SigV4 canonicalization**: Canonical URI construction per AWS SigV4 spec (`CanonicalizeKeyForSigning`)

The abstraction is defined in `SharpS3.Protocol.IKeyEncodingService` with a default implementation `SharpS3.Protocol.KeyEncodingService`. Both `SharpS3Client` and `SharpS3Server` initialize a default instance, and custom implementations can be injected via:

```csharp
// Client
var options = new SharpS3ClientOptions { KeyEncodingService = new CustomKeyEncodingService() };

// Server
var settings = new SharpS3Settings { KeyEncodingService = new CustomKeyEncodingService() };
```

The generator (`XmlSerializerSourceGenerator`) uses `S3XmlEncodingHelperIsListing(tag)` to determine which XML elements should be URL-encoded when `encoding-type=url` is specified in listing operations.

## How to Contribute

### Building the Project

You can build the entire solution using the .NET CLI:

```bash
dotnet build --configuration Release
```

### Working with Source Generators (`SharpS3.Generators`)

If you are modifying or extending XML serialization or generator logic:

- **Target Framework**: `SharpS3.Generators` targets `netstandard2.0` as required by the Roslyn compiler infrastructure.
- **Testing Generators**: When changing generator logic, add or update tests in [`SharpS3.Generators.Tests.Unit`](https://github.com/danielklecha/SharpS3/tree/main/SharpS3.Generators.Tests.Unit).
- **IDE Caching**: Visual Studio and IDEs may cache generator outputs in background compiler processes. If generated code does not appear to reflect edits immediately, rebuild the solution or restart the IDE Roslyn language server.

### Running Tests

We use MSTest for testing. To run all tests and collect coverage information, use:

```bash
dotnet test --configuration Release /p:CollectCoverage=true /p:CoverletOutput=TestResults/ /p:CoverletOutputFormat="opencover,lcov"
```

Please ensure all tests pass before submitting a pull request.

The filesystem cross-volume test is inconclusive unless `SHARPS3_TEST_ALTERNATE_VOLUME` points to a writable
directory on a different filesystem from the system temporary directory. The test creates and removes a uniquely
named directory there.

### Code Coverage

When running tests with the coverage flags as shown above, coverage reports are generated in the `TestResults/` directory.

- **Local Review**: You can use tools like [ReportGenerator](https://github.com/danielpalme/ReportGenerator) to convert the `opencover` or `lcov` reports into a human-readable HTML format for local review.
- **CI/CD Integration**: Our CI pipeline automatically publishes coverage reports to [Coveralls](https://coveralls.io/) for every push and pull request.

### Test File Naming Conventions

All test files across `SharpS3.Tests.Unit`, `SharpS3.Tests.Integration`, and `SharpS3.Generators.Tests.Unit` must follow the consistent naming convention:

- **Single-file test suites**: `<name>Tests.cs`
  - Examples: `S3RequestTests.cs`, `SerializationHelperTests.cs`, `AwsSignatureV4Tests.cs`, `BoundedReadStreamTests.cs`.
- **Partitioned or area-specific test suites**: `<name>Tests.<area>.cs`
  - Used for large test suites partitioned across multiple partial class files or specialized testing areas (e.g. coverage, security, lifecycle).
  - Examples: `SharpS3ClientTests.Comprehensive.cs`, `SharpS3ClientTests.Coverage.cs`, `S3RequestDispatcherTests.Comprehensive.cs`, `FileSystemStorageBackendTests.Security.cs`, `XmlSerializerSourceGeneratorTests.Generation.cs`.
- **Non-test support files**: Base classes and mock/test infrastructure should clearly reflect their helper role without the `<name>Tests` suffix (e.g. `SharpS3IntegrationTestBase.cs`, `SharpS3TestHttpHandler.cs`, `MockHttpMessageHandler.cs`, `CSharpSourceGeneratorVerifier.cs`).

### Coding Standards

- Follow standard C# naming conventions and best practices.
- Adhere to the rules defined in the [.editorconfig](https://github.com/danielklecha/SharpS3/blob/main/.editorconfig) file.
- Keep methods focused and classes loosely coupled.

### Pull Request Process

1. **Create a Branch**: Use a descriptive name for your branch (e.g., `feature/add-bucket-lifecycle` or `bugfix/fix-serialization-error`).
2. **Commit Changes**: Make atomic commits with clear, descriptive messages.
3. **Draft Pull Request**: If your work is still in progress, open a Draft Pull Request to get early feedback.
4. **Final Pull Request**: Ensure your branch is up-to-date with `main` and all CI checks pass.
5. **Review**: At least one maintainer will review your PR before merging.

## Maintainer Notes: Releasing Maintenance Branches

When creating a maintenance branch for an older version (e.g., creating branch `v1.x` after `v2` is already released):

1. **Modify Release Workflow**: In the new maintenance branch, update the `.github/workflows/create-release.yml` file so that new releases do not overwrite the "Latest" tag on GitHub:
   ```yaml
   # Change this:
   # gh release create "$tag" --generate-notes
   # To this:
   gh release create "$tag" --generate-notes --latest=false
   ```
2. **Push Tags**: When you push a new release tag from this branch (e.g., `v1.1.2`), the GitHub Action will build and publish it to NuGet, but it will not mark it as the latest release on GitHub.

## Reporting Issues

If you find a bug or have a feature request, please search the [existing issues](https://github.com/danielklecha/SharpS3/issues) before opening a new one.

---

By contributing to this project, you agree that your contributions will be licensed under the project's [MIT License](LICENSE).
