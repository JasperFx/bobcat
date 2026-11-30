// #region booking-model
// Imported from an eventmodelers.ai board by `bobcat import-event-model`.
//
// This is ordinary C# and nothing regenerates it. The segmentation an import performs is a
// set of reported guesses, so a wrong guess is a one-line edit here rather than a re-import.

using System;
using JasperFx.Events.EventModeling;
using Shelter;
using Shelter.Volunteering;

namespace Shelter.Booking;

public class BookingModel : EventModelDefinition
{
    public override void Configure(EventModelBuilder model)
    {
        model.InChapter("Booking");
        // ⚠ inferred: 2 of the 2 commands here decide against Appointment, so it is the
        // default; .Against<T>() on a slice replaces it, and .NoAggregate() says it has none.
        model.ForAggregate<Appointment>().Inferred();

        // From chapter 'Booking', actor 'System'.
        // ⚠ inferred: starts the Appointment stream — no example gives it an earlier Appointment event; 'Appointment' is the subject 3 of its 3 events share.
        model.Automation("ProposeHomeCheckAppointment")
            .TriggeredBy(TriggerKind.MessageHandler)
            .Command<ProposeHomeCheckAppointment>()
            .StartsStream<Appointment>().Inferred()
            .Emits<HomeCheckAppointmentProposed>()
            .OnStream<Appointment>()
            .LinksToSpecification("ProposeHomeCheckAppointment/home check proposed", new SpecificationBody
            {
                Act = SpecificationActDescriptor.MessageReceived("ProposeHomeCheckAppointment"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("HomeCheckAppointmentProposed"),
                ],
            });

        // From chapter 'Booking', actor 'System'.
        // ⚠ inferred: starts the Appointment stream — no example gives it an earlier Appointment event; 'Appointment' is the subject 3 of its 3 events share.
        model.Automation("ProposeFosterHandoverAppointment")
            .TriggeredBy(TriggerKind.MessageHandler)
            .Command<ProposeFosterHandoverAppointment>()
            .StartsStream<Appointment>().Inferred()
            .Emits<FosterHandoverAppointmentProposed>()
            .OnStream<Appointment>()
            .LinksToSpecification("ProposeFosterHandoverAppointment/foster proposed", new SpecificationBody
            {
                Act = SpecificationActDescriptor.MessageReceived("ProposeFosterHandoverAppointment"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("FosterHandoverAppointmentProposed"),
                ],
            });

        // #region confirm-appointment
        // From chapter 'Booking', actor 'Member'.
        // ⚠ inferred: decides against Appointment — its examples give Appointment events before it appends; 'Appointment' is the subject 3 of its 3 events share.
        model.Command<ConfirmAppointment>()
            .Emits<AppointmentConfirmed>()
            .OnStream<Appointment>()
            .LinksToSpecification("ConfirmAppointment/confirmed", new SpecificationBody
            {
                GivenEvents =
                [
                    new GivenEventDescriptor("HomeCheckAppointmentProposed"),
                ],
                Act = SpecificationActDescriptor.MessageReceived("ConfirmAppointment"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("AppointmentConfirmed"),
                ],
            });
        // #endregion confirm-appointment

        // From chapter 'Booking', actor 'Staff'.
        // ⚠ inferred: decides against Appointment — its examples give Appointment events before it appends; 'Appointment' is the subject 3 of its 3 events share.
        model.Command<CancelAppointment>()
            .Emits<AppointmentCancelled>()
            .OnStream<Appointment>()
            .LinksToSpecification("CancelAppointment/cancelled", new SpecificationBody
            {
                GivenEvents =
                [
                    new GivenEventDescriptor("AppointmentConfirmed"),
                ],
                Act = SpecificationActDescriptor.MessageReceived("CancelAppointment"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("AppointmentCancelled"),
                ],
            });

        // The fields the board declares, so the model carries them before the code does (jasperfx#1299).
        // Once a type has members, what the code says wins; a field declared here that the code lacks is a hotspot.
        model.Shape<Appointment>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<ConfirmAppointment>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<CancelAppointment>()
            .Field("Id").OfType<Guid>().Identity();
    }
}
// #endregion booking-model
