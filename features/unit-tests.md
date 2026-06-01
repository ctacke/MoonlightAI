# MoonlightAI Unit Test Authoring Feature

## Objective

Expand MoonlightAI to support autonomous authoring of C# unit tests using cloud-based LLM providers.

The system will:

* discover source projects
* generate test projects when necessary
* author unit tests incrementally
* validate tests by executing them
* repair failing tests iteratively
* commit successful results to git

---

# Technical Requirements

## Target Framework

* Test projects must target the same .NET version as the source assembly being tested.
* Multi-targeted projects should use the first compatible target framework unless otherwise specified.

## Test Project Structure

Test projects must:

* use the naming format:
  `[SourceProjectName].Unit.Tests.csproj`
* exist under a root-level `Tests` folder

Example:

```text
/src/MyLibrary/MyLibrary.csproj
/Tests/MyLibrary.Unit.Tests/MyLibrary.Unit.Tests.csproj
```

## Test Frameworks

Required packages:

* xUnit
* Moq
* FluentAssertions v7 only.  Do *NOT* use v8 or later

---

# LLM Architecture

## Provider Abstraction

Define an abstraction layer for LLM providers.

Interfaces:

* `ITestGenerationModel`
* `ITestGenerationRequest`
* `ITestGenerationResponse`

Initial implementation:

* Claude API provider

Future implementations:

* OpenAI
* local models
* Azure OpenAI

## Configuration

The user must configure:

* provider type
* API key
* optional model name
* optional temperature/settings

---

# Test Generation Requirements

## Type-Based Generation

Tests are generated per selected type.

Workflow:

1. User selects a source type
2. Create git branch from default branch:
   `tests/moonlight-[typename]`
3. Create or locate matching test project
4. Create test class:
   `[TypeName]Tests`

## Method Coverage

Generate tests for:

* public instance methods
* public static methods
* public constructors
* async methods
* observable exception behavior

Do not generate tests for:

* private methods
* trivial property accessors
* compiler-generated members

## Test Style

Tests must use Arrange / Act / Assert formatting.

Example:

```csharp
[Fact]
public async Task MethodName_WhenCondition_ExpectedBehavior()
{
    // arrange

    // act

    // assert
}
```

`[Theory]` may be used when appropriate.

---

# Autonomous Execution Workflow

## Incremental Authoring

The system must generate and validate ONE test at a time.

For each generated test:

1. Add test
2. Build solution
3. Execute single test
4. Repair failures if necessary
5. Repeat until passing
6. Continue to next test

## Repair Attempts

If a generated test fails:

* the system may attempt automated repair up to 5 times

If still failing:

* mark test as skipped
* log diagnostic details
* continue processing

## Final Validation

After all tests for a type are generated:

1. Execute all tests for the type
2. Ensure successful build and test execution
3. Commit changes to the git branch

---

# Source Code Safety Rules

If a bug in the Source Code is found when creating a test, Moonlight is allowed to fix it.
- check in the fixed code on the test branch with commit comments describing the bug once the test passes

Do not modify production code unless a bug is found.  Do not refactor.

Prefer:

* dependency injection
* adapters
* interfaces
* mocks

over modifying business logic.

---

# Development Procedure

Implement in phases:

1. Define feature architecture
2. Ask clarifying questions
3. Create core abstractions and models
4. Implement provider integrations
5. Implement test generation pipeline
6. Implement autonomous execution workflow
7. Add diagnostics and retry logic
8. Validate with integration tests
9. Final verification and cleanup
