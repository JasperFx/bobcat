using Bobcat.EventModel.Emlang;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// bobcat#957: the <c>Id</c> of a command that decides against an existing stream is that stream's
/// identity, typed as the aggregate's own <c>Id</c> is: a string for a stream keyed by a natural key, the
/// declared strong-typed id when there is one, and a <c>Guid</c> otherwise. A specification arranges a
/// string-keyed stream with a string local, so a <c>Guid</c> here is a stub that specification does not
/// compile against.
/// </summary>
public class CommandStubIdentityTests
{
    // Customer is keyed by the email its first event marks, so the stream's identity is a string.
    // Rename Customer decides against the stream Register Customer starts.
    private const string NaturalKey =
        """
        { "slices": [
          { "title": "Register", "aggregates": ["Customer"],
            "commands": [ { "title": "Register Customer", "aggregate": "Customer", "fields": [
              { "name": "name", "type": "String" } ] } ],
            "events": [ { "title": "Customer Registered", "aggregate": "Customer", "fields": [
              { "name": "email", "type": "String", "idAttribute": true },
              { "name": "name", "type": "String" } ] } ],
            "specifications": [ { "title": "Registers",
              "given": [],
              "when": [ { "title": "Register Customer", "type": "COMMAND", "fields": [ { "name": "name", "example": "Ann" } ] } ],
              "then": [ { "title": "Customer Registered", "type": "EVENT", "fields": [ { "name": "name", "example": "Ann" } ] } ] } ] },
          { "title": "Rename", "aggregates": ["Customer"],
            "commands": [ { "title": "Rename Customer", "aggregate": "Customer", "fields": [
              { "name": "name", "type": "String" } ] } ],
            "events": [ { "title": "Customer Renamed", "aggregate": "Customer", "fields": [
              { "name": "name", "type": "String" } ] } ],
            "specifications": [ { "title": "Renames",
              "given": [ { "title": "Customer Registered", "type": "EVENT", "fields": [ { "name": "name", "example": "Ann" } ] } ],
              "when": [ { "title": "Rename Customer", "type": "COMMAND", "fields": [ { "name": "name", "example": "Anne" } ] } ],
              "then": [ { "title": "Customer Renamed", "type": "EVENT", "fields": [ { "name": "name", "example": "Anne" } ] } ] } ] } ] }
        """;

    // The same two slices on a stream whose handler mints a Guid identity
    private const string MintedIdentity =
        """
        { "slices": [
          { "title": "Apply", "aggregates": ["Application"],
            "commands": [ { "title": "Submit Application", "aggregate": "Application", "fields": [
              { "name": "areas", "type": "String" } ] } ],
            "events": [ { "title": "Application Submitted", "aggregate": "Application", "fields": [
              { "name": "applicationId", "type": "UUID", "idAttribute": true },
              { "name": "areas", "type": "String" } ] } ],
            "specifications": [ { "title": "Submits",
              "given": [],
              "when": [ { "title": "Submit Application", "type": "COMMAND", "fields": [ { "name": "areas", "example": "dogs" } ] } ],
              "then": [ { "title": "Application Submitted", "type": "EVENT", "fields": [ { "name": "areas", "example": "dogs" } ] } ] } ] },
          { "title": "Withdraw", "aggregates": ["Application"],
            "commands": [ { "title": "Withdraw Application", "aggregate": "Application", "fields": [
              { "name": "reason", "type": "String" } ] } ],
            "events": [ { "title": "Application Withdrawn", "aggregate": "Application", "fields": [
              { "name": "reason", "type": "String" } ] } ],
            "specifications": [ { "title": "Withdraws",
              "given": [ { "title": "Application Submitted", "type": "EVENT", "fields": [ { "name": "areas", "example": "dogs" } ] } ],
              "when": [ { "title": "Withdraw Application", "type": "COMMAND", "fields": [ { "name": "reason", "example": "moved" } ] } ],
              "then": [ { "title": "Application Withdrawn", "type": "EVENT", "fields": [ { "name": "reason", "example": "moved" } ] } ] } ] } ] }
        """;

    // bobcat#959: Customer is keyed by a string, Store by a Guid. Enroll Customer decides against both,
    // so it addresses each by its own {Aggregate}Id; Customer Profile is projected from Customer's stream.
    private const string TwoStreams =
        """
        { "slices": [
          { "title": "Register", "aggregates": ["Customer"],
            "commands": [ { "title": "Register Customer", "aggregate": "Customer", "fields": [
              { "name": "name", "type": "String" } ] } ],
            "events": [ { "title": "Customer Registered", "aggregate": "Customer", "fields": [
              { "name": "email", "type": "String", "idAttribute": true },
              { "name": "name", "type": "String" } ] } ],
            "specifications": [ { "title": "Registers",
              "given": [],
              "when": [ { "title": "Register Customer", "type": "COMMAND", "fields": [ { "name": "name", "example": "Ann" } ] } ],
              "then": [ { "title": "Customer Registered", "type": "EVENT", "fields": [ { "name": "name", "example": "Ann" } ] } ] } ] },
          { "title": "Open", "aggregates": ["Store"],
            "commands": [ { "title": "Open Store", "aggregate": "Store", "fields": [
              { "name": "city", "type": "String" } ] } ],
            "events": [ { "title": "Store Opened", "aggregate": "Store", "fields": [
              { "name": "storeId", "type": "UUID", "idAttribute": true },
              { "name": "city", "type": "String" } ] } ],
            "specifications": [ { "title": "Opens",
              "given": [],
              "when": [ { "title": "Open Store", "type": "COMMAND", "fields": [ { "name": "city", "example": "Austin" } ] } ],
              "then": [ { "title": "Store Opened", "type": "EVENT", "fields": [ { "name": "city", "example": "Austin" } ] } ] } ] },
          { "title": "Enroll", "aggregates": ["Customer", "Store"],
            "commands": [ { "title": "Enroll Customer", "fields": [
              { "name": "tier", "type": "String" } ] } ],
            "events": [ { "title": "Customer Enrolled", "aggregate": "Customer", "fields": [
              { "name": "tier", "type": "String" } ] } ],
            "specifications": [ { "title": "Enrolls",
              "given": [ { "title": "Customer Registered", "type": "EVENT", "fields": [ { "name": "name", "example": "Ann" } ] },
                         { "title": "Store Opened", "type": "EVENT", "fields": [ { "name": "city", "example": "Austin" } ] } ],
              "when": [ { "title": "Enroll Customer", "type": "COMMAND", "fields": [ { "name": "tier", "example": "gold" } ] } ],
              "then": [ { "title": "Customer Enrolled", "type": "EVENT", "fields": [ { "name": "tier", "example": "gold" } ] } ] } ] },
          { "title": "Profile", "aggregates": ["Customer"],
            "events": [ { "title": "Customer Registered", "aggregate": "Customer", "fields": [
              { "name": "email", "type": "String", "idAttribute": true },
              { "name": "name", "type": "String" } ] } ],
            "readmodels": [ { "title": "Customer Profile", "aggregate": "Customer", "fields": [
              { "name": "name", "type": "String" } ] } ] },
          { "title": "Directory", "aggregates": ["Store"],
            "events": [ { "title": "Store Opened", "aggregate": "Store", "fields": [
              { "name": "storeId", "type": "UUID", "idAttribute": true },
              { "name": "city", "type": "String" } ] } ],
            "readmodels": [ { "title": "Store Listing", "aggregate": "Store", "fields": [
              { "name": "city", "type": "String" } ] } ] } ] }
        """;

    private static ImportedEventModel model(string json, string ns)
        => EmlangImport.ToCurated(EventModelersJsonReader.Read(json), ns, ns).Model;

    private static string stubs(string json, string ns, bool typed = false)
    {
        var imported = model(json, ns);
        var ids = typed ? StrongTypedIds.For(imported, CSharpModelWriter.StubNames(imported)) : StrongTypedIds.None;

        return CSharpModelWriter.Write(imported, ns, null, perChapter: false, ids).AllStubs();
    }

    [Fact]
    public void a_command_against_a_string_keyed_stream_is_addressed_by_a_string()
    {
        var imported = model(NaturalKey, "Customers");
        CSharpModelWriter.StreamIdentityType(imported, "Customer").ShouldBe("string");
        CSharpModelWriter.DefaultIdType(imported, "RenameCustomer").ShouldBe("string");

        var generated = stubs(NaturalKey, "Customers");

        generated.ShouldContain("public record RenameCustomer(string Id, string Name);");
        generated.ShouldNotContain("RenameCustomer(Guid Id");

        // The aggregate and the command that starts the stream already said so
        generated.ShouldContain("public record RegisterCustomer(string Id, string Name);");
    }

    [Fact]
    public void a_command_against_a_strong_typed_stream_is_addressed_by_the_declared_id()
    {
        var imported = model(NaturalKey, "Customers");
        var ids = StrongTypedIds.For(imported, CSharpModelWriter.StubNames(imported));
        CSharpModelWriter.DefaultIdType(imported, "RenameCustomer", ids).ShouldBe("CustomerId");

        var generated = stubs(NaturalKey, "Customers", typed: true);

        generated.ShouldContain("public record RenameCustomer(CustomerId Id, string Name);");
    }

    [Fact]
    public void a_command_against_a_guid_keyed_stream_keeps_its_guid()
    {
        var imported = model(MintedIdentity, "Applications");
        CSharpModelWriter.StreamIdentityType(imported, "Application").ShouldBe("Guid");
        CSharpModelWriter.DefaultIdType(imported, "WithdrawApplication").ShouldBe("Guid");

        stubs(MintedIdentity, "Applications").ShouldContain("public record WithdrawApplication(Guid Id, string Reason);");
    }

    [Fact]
    public void a_command_against_several_streams_addresses_a_string_keyed_one_by_a_string()
    {
        var imported = model(TwoStreams, "Loyalty");
        CSharpModelWriter.StreamIdFieldsOf(imported, "EnrollCustomer").ShouldBe(["CustomerId", "StoreId"], ignoreOrder: true);

        var generated = stubs(TwoStreams, "Loyalty");

        // bobcat#959: each {Aggregate}Id takes the identity of the stream it addresses
        generated.ShouldContain("public record EnrollCustomer(string Tier, string CustomerId, Guid StoreId);", Case.Sensitive);
    }

    [Fact]
    public void a_read_model_projected_from_a_string_keyed_stream_is_keyed_by_a_string()
    {
        var imported = model(TwoStreams, "Loyalty");
        CSharpModelWriter.DefaultIdType(imported, "CustomerProfile").ShouldBe("string");

        // The read model of a Guid stream keeps its Guid
        CSharpModelWriter.DefaultIdType(imported, "StoreListing").ShouldBe("Guid");

        var generated = stubs(TwoStreams, "Loyalty");
        generated.ShouldContain("public record CustomerProfile(string Id, string Name);", Case.Sensitive);
        generated.ShouldContain("public record StoreListing(Guid Id, string City);", Case.Sensitive);
    }
}
