using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Kernel.Firmament.Diagnostics;
using Aetheris.Kernel.Firmament.Lowering;
using Aetheris.Kernel.Firmament.Mapping;
using Aetheris.Kernel.Firmament.Parsing;
using Aetheris.Kernel.Firmament.Validation;
using Aetheris.Kernel.Firmament.Compatibility.V1;

namespace Aetheris.Kernel.Firmament;

public sealed class FirmamentCompiler
{
    public FirmamentCompileResult Compile(FirmamentCompileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // V1 execution is retained as a compatibility lane. V2 callers use the V2 pipeline.
        var parseResult = new LegacyFirmamentV1SourceReader().ReadAuto(request.Document.SourceText);
        if (!parseResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(parseResult.Diagnostics));
        }

        var retired = parseResult.Value.Ops.Entries.FirstOrDefault(op => op.KnownKind is
            ParsedModel.FirmamentKnownOpKind.Add or ParsedModel.FirmamentKnownOpKind.Subtract or ParsedModel.FirmamentKnownOpKind.Intersect);
        if (retired is not null)
            return new FirmamentCompileResult(KernelResult<FirmamentCompilationArtifact>.Failure(
                [FirmamentBooleanMigration.Retired(retired.OpName)]));

        var schemaValidationResult = FirmamentSchemaValidator.Validate(parseResult.Value);
        if (!schemaValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(schemaValidationResult.Diagnostics));
        }

        var primitiveValidationResult = FirmamentPrimitiveRequiredFieldValidator.Validate(parseResult.Value);
        if (!primitiveValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(primitiveValidationResult.Diagnostics));
        }

        var booleanValidationResult = FirmamentBooleanRequiredFieldValidator.Validate(parseResult.Value);
        if (!booleanValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(booleanValidationResult.Diagnostics));
        }

        var patternValidationResult = FirmamentPatternRequiredFieldValidator.Validate(parseResult.Value);
        if (!patternValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(patternValidationResult.Diagnostics));
        }

        var validationValidationResult = FirmamentValidationRequiredFieldValidator.Validate(parseResult.Value);
        if (!validationValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(validationValidationResult.Diagnostics));
        }

        var targetShapeValidationResult = FirmamentValidationTargetShapeValidator.Validate(parseResult.Value);
        if (!targetShapeValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(targetShapeValidationResult.Diagnostics));
        }

        var documentCoherenceValidationResult = FirmamentDocumentCoherenceValidator.Validate(targetShapeValidationResult.Value);
        if (!documentCoherenceValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(documentCoherenceValidationResult.Diagnostics));
        }

        var pmiValidationResult = FirmamentPmiValidator.Validate(documentCoherenceValidationResult.Value);
        if (!pmiValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(pmiValidationResult.Diagnostics));
        }

        var validatedDocument = documentCoherenceValidationResult.Value;
        var compiledSchema = FirmamentCompiledSchemaMapper.Map(validatedDocument.Schema);

        var primitiveLoweringResult = FirmamentPrimitiveLowerer.Lower(validatedDocument);
        if (!primitiveLoweringResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(primitiveLoweringResult.Diagnostics));
        }

        var primitiveExecutionResult = FirmamentPrimitiveExecutor.Execute(primitiveLoweringResult.Value);
        if (!primitiveExecutionResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(primitiveExecutionResult.Diagnostics));
        }

        var schemaDfmValidationResult = FirmamentSchemaCncDfmValidator.Validate(compiledSchema, primitiveExecutionResult.Value);
        if (!schemaDfmValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(schemaDfmValidationResult.Diagnostics));
        }

        var enclosedVoidValidationResult = FirmamentSchemaEnclosedVoidValidator.Validate(primitiveExecutionResult.Value, compiledSchema);
        if (!enclosedVoidValidationResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(enclosedVoidValidationResult.Diagnostics));
        }

        var validationExecutionResult = FirmamentValidationExecutor.Execute(validatedDocument, primitiveExecutionResult.Value);
        if (!validationExecutionResult.IsSuccess)
        {
            return new FirmamentCompileResult(
                KernelResult<FirmamentCompilationArtifact>.Failure(validationExecutionResult.Diagnostics));
        }

        return new FirmamentCompileResult(
            KernelResult<FirmamentCompilationArtifact>.Success(
                new FirmamentCompilationArtifact(
                    ArtifactKind: "firmament-placement-executed",
                    ParsedDocument: validatedDocument,
                    CompiledSchema: compiledSchema,
                    PrimitiveLoweringPlan: primitiveLoweringResult.Value,
                    PrimitiveExecutionResult: primitiveExecutionResult.Value,
                    ValidationExecutionResult: validationExecutionResult.Value)));
    }
}
