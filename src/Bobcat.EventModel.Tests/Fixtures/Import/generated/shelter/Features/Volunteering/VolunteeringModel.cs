// Imported from an eventmodelers.ai board by `bobcat import-event-model`.
//
// This is ordinary C# and nothing regenerates it. The segmentation an import performs is a
// set of reported guesses, so a wrong guess is a one-line edit here rather than a re-import.

using System;
using JasperFx.Events.EventModeling;
using Shelter;
using Shelter.Booking;

namespace Shelter.Volunteering;

public class VolunteeringModel : EventModelDefinition
{
    public override void Configure(EventModelBuilder model)
    {
        model.InChapter("Volunteering");
        // ⚠ inferred: 3 of the 5 commands here decide against VolunteerApplication, so it is the
        // default; .Against<T>() on a slice replaces it, and .NoAggregate() says it has none.
        model.ForAggregate<VolunteerApplication>().Inferred();
        model.Aggregate<HomeCheck>();

        // From chapter 'Volunteering', actor 'Volunteer'.
        // ⚠ inferred: starts the VolunteerApplication stream — no example gives it an earlier VolunteerApplication event; 'VolunteerApplication' is the subject 3 of its 4 events share.
        model.Command<ApplyToVolunteer>()
            .StartsStream<VolunteerApplication>().Inferred()
            .Emits<VolunteerApplicationSubmitted>()
            .OnStream<VolunteerApplication>()
            .LinksToSpecification("ApplyToVolunteer/submitted", new SpecificationBody
            {
                Act = SpecificationActDescriptor.MessageReceived("ApplyToVolunteer"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("VolunteerApplicationSubmitted"),
                ],
            });

        // From chapter 'Volunteering', actor 'Admin'.
        // ⚠ inferred: decides against VolunteerApplication — its examples give VolunteerApplication events before it appends; 'VolunteerApplication' is the subject 3 of its 4 events share.
        model.Command<ReviewVolunteerApplication>()
            .Emits<VolunteerApplicationReviewed>()
            .OnStream<VolunteerApplication>()
            .LinksToSpecification("ReviewVolunteerApplication/reviewed", new SpecificationBody
            {
                GivenEvents =
                [
                    new GivenEventDescriptor("VolunteerApplicationSubmitted"),
                ],
                Act = SpecificationActDescriptor.MessageReceived("ReviewVolunteerApplication"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("VolunteerApplicationReviewed"),
                ],
            });

        // From chapter 'Volunteering', actor 'Admin'.
        // ⚠ inferred: decides against VolunteerApplication — its examples give VolunteerApplication events before it appends; 'VolunteerApplication' is the subject 3 of its 4 events share.
        model.Command<ApproveVolunteer>()
            .Emits<VolunteerApproved>()
            .OnStream<VolunteerApplication>()
            .LinksToSpecification("ApproveVolunteer/approved", new SpecificationBody
            {
                GivenEvents =
                [
                    new GivenEventDescriptor("VolunteerApplicationReviewed"),
                ],
                Act = SpecificationActDescriptor.MessageReceived("ApproveVolunteer"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("VolunteerApproved"),
                ],
            });

        // From chapter 'Volunteering', actor 'Admin'.
        // ⚠ inferred: decides against VolunteerApplication — its examples give VolunteerApplication events before it appends; 'VolunteerApplication' is the subject 3 of its 4 events share.
        model.Command<RejectVolunteerApplication>()
            .Emits<VolunteerApplicationRejected>()
            .OnStream<VolunteerApplication>()
            .LinksToSpecification("RejectVolunteerApplication/rejected", new SpecificationBody
            {
                GivenEvents =
                [
                    new GivenEventDescriptor("VolunteerApplicationReviewed"),
                ],
                Act = SpecificationActDescriptor.MessageReceived("RejectVolunteerApplication"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("VolunteerApplicationRejected"),
                ],
            });

        // From chapter 'Volunteering', actor 'Staff'.
        // ⚠ starts the HomeCheck stream? It is inferred to decide against HomeCheck, but the only HomeCheck events its examples give first, ApplicationReviewed, come from chapter 'ShelterReviewsApplication', which was not imported. If it starts the stream, import with --starts-stream RequestHomeCheck=HomeCheck.
        model.Command<RequestHomeCheck>()
            .Against<HomeCheck>().Inferred()
            .Emits<HomeCheckRequested>()
            .OnStream<HomeCheck>()
            .LinksToSpecification("RequestHomeCheck/requested", new SpecificationBody
            {
                GivenEvents =
                [
                    new GivenEventDescriptor("ApplicationReviewed"),
                ],
                Act = SpecificationActDescriptor.MessageReceived("RequestHomeCheck"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("HomeCheckRequested"),
                ],
            });

        // From chapter 'Volunteering', actor 'Volunteer'.
        // ⚠ inferred: decides against HomeCheck — its examples give HomeCheck events before it appends; 'HomeCheck' is the subject 2 of its 3 events share.
        // ⚠ inferred: decides against VolunteerApplication — its examples give VolunteerApproved from the VolunteerApplication stream; 'VolunteerApplication' is the subject 3 of its 4 events share.
        // ⚠ draws on several streams (HomeCheck, VolunteerApplication): choose several [WriteModel] IEventStream<T> parameters or a DCB decider (bobcat#443).
        model.Command<AcceptHomeCheckAssignment>()
            .Against<HomeCheck>().Inferred()
            .Against<VolunteerApplication>().Inferred()
            .Emits<HomeCheckAssignmentAccepted>()
            .OnStream<HomeCheck>()
            .LinksToSpecification("AcceptHomeCheckAssignment/accepted", new SpecificationBody
            {
                GivenEvents =
                [
                    new GivenEventDescriptor("HomeCheckRequested"),
                    new GivenEventDescriptor("VolunteerApproved"),
                ],
                Act = SpecificationActDescriptor.MessageReceived("AcceptHomeCheckAssignment"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("HomeCheckAssignmentAccepted"),
                ],
            });

        // The fields the board declares, so the model carries them before the code does (jasperfx#1299).
        // Once a type has members, what the code says wins; a field declared here that the code lacks is a hotspot.
        model.Shape<VolunteerApplication>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<HomeCheck>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<ReviewVolunteerApplication>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<ApproveVolunteer>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<RejectVolunteerApplication>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<RequestHomeCheck>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<AcceptHomeCheckAssignment>()
            .Field("HomeCheckId").OfType<Guid>().Identity()
            .Field("VolunteerApplicationId").OfType<Guid>().Identity();
    }
}
