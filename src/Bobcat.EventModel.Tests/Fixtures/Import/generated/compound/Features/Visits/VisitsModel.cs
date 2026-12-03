// Imported from an eventmodelers.ai board by `bobcat import-event-model`.
//
// This is ordinary C# and nothing regenerates it. The segmentation an import performs is a
// set of reported guesses, so a wrong guess is a one-line edit here rather than a re-import.

using System;
using JasperFx.Events.EventModeling;
using Clinic;

namespace Clinic.Visits;

public class VisitsModel : EventModelDefinition
{
    public override void Configure(EventModelBuilder model)
    {
        model.InChapter("Visits");
        model.Aggregate<Clinician>().IdentifiedBy<ClinicianId>();
        model.Aggregate<Encounter>();

        // From chapter 'Register Clinician', actor ''.
        model.Command<RegisterClinician>()
            .Against<Clinician>()
            .Emits<ClinicianRegistered>()
            .OnStream<Clinician>();

        // From chapter 'Open Encounter', actor ''.
        model.Command<OpenEncounter>()
            .Against<Encounter>()
            .Emits<EncounterOpened>()
            .OnStream<Encounter>();

        // The fields the board declares, so the model carries them before the code does (jasperfx#1299).
        // Once a type has members, what the code says wins; a field declared here that the code lacks is a hotspot.
        model.Shape<Clinician>()
            .Field("Id").OfType<ClinicianId>().Identity();

        model.Shape<Encounter>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<RegisterClinician>()
            .Field("ClinicianId").OfType<ClinicianId>().Identity()
            .Field("Name").OfType<string>();

        model.Shape<OpenEncounter>()
            .Field("PatientId").OfType<Guid>().Identity()
            .Field("VisitNumber").OfType<int>().Identity()
            .Field("Reason").OfType<string>();

        model.Shape<ClinicianRegistered>()
            .Field("ClinicianId").OfType<ClinicianId>().Identity()
            .Field("Name").OfType<string>();

        model.Shape<EncounterOpened>()
            .Field("PatientId").OfType<Guid>().Identity()
            .Field("VisitNumber").OfType<int>().Identity()
            .Field("Reason").OfType<string>();
    }
}
