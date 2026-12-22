using System.Reflection;
using CloudSharp.Core.UseCases;
using FluentResults;
using NUnit.Framework;
using NetArchTest.Rules;

namespace CloudSharp.Architecture.Tests.DependencyRules;

/// <summary>유즈케이스는 혼자 책임을 완수한다. 유즈케이스를 조합하는 일은 Worker 파이프라인과 어댑터가 맡는다.</summary>
[TestFixture]
public class UseCaseDependencyRulesTests
{
    [Test]
    public void UseCaseTypes_ShouldNotReceiveOtherUseCases()
    {
        var useCaseTypes = ArchitectureTestContext.CoreAssembly.GetTypes()
            .Where(type => type.Namespace?.StartsWith("CloudSharp.Core.UseCases", StringComparison.Ordinal) ?? false);

        Assert.That(FindUseCaseInjections(useCaseTypes), Is.Empty);
    }

    [Test]
    public void UseCaseTypes_ShouldNotDependOnWorkerPipeline()
    {
        var result = Types.InAssembly(ArchitectureTestContext.CoreAssembly)
            .That()
            .ResideInNamespaceStartingWith("CloudSharp.Core.UseCases")
            .Should()
            .NotHaveDependencyOn("CloudSharp.Core.Workers")
            .GetResult();

        ArchitectureTestContext.AssertSuccessful(
            result,
            "The worker pipeline calls use cases, never the other way around.");
    }

    [Test]
    public void WorkerPipelineTypes_ShouldNotBeUseCases()
    {
        var useCases = ArchitectureTestContext.CoreAssembly.GetTypes()
            .Where(type => type.Namespace?.StartsWith("CloudSharp.Core.Workers", StringComparison.Ordinal) ?? false)
            .Where(IsUseCase)
            .Select(type => type.FullName);

        Assert.That(useCases, Is.Empty);
    }

    [TestCase(typeof(InterfaceInjectionViolationFixture))]
    [TestCase(typeof(ConcreteInjectionViolationFixture))]
    public void InjectionRule_ShouldReportAnIntentionalViolation(Type fixture) =>
        Assert.That(FindUseCaseInjections([fixture]), Has.Length.EqualTo(1));

    // 구체 클래스 주입은 IUseCase<,> 매개변수만 찾으면 놓친다.
    private static string[] FindUseCaseInjections(IEnumerable<Type> types) =>
        types.SelectMany(type => type.GetConstructors(
                    BindingFlags.Instance
                    | BindingFlags.Public
                    | BindingFlags.NonPublic)
                .SelectMany(constructor => constructor.GetParameters())
                .Where(parameter => IsUseCase(parameter.ParameterType))
                .Select(parameter => $"{type.FullName} <- {parameter.ParameterType}"))
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static bool IsUseCase(Type type) =>
        type.GetInterfaces().Append(type).Any(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IUseCase<,>));

    private sealed class FakeUseCase : IUseCase<int, int>
    {
        public Task<Result<int>> ExecuteAsync(int input, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Ok(input));
    }

    private sealed class InterfaceInjectionViolationFixture(IUseCase<int, int> other)
    {
        public IUseCase<int, int> Other { get; } = other;
    }

    private sealed class ConcreteInjectionViolationFixture(FakeUseCase other)
    {
        public FakeUseCase Other { get; } = other;
    }
}
