// Imported from an eventmodelers.ai board by `bobcat import-event-model`.
//
// This is ordinary C# and nothing regenerates it. The segmentation an import performs is a
// set of reported guesses, so a wrong guess is a one-line edit here rather than a re-import.

using System;
using JasperFx.Events.EventModeling;
using K9Crush;

namespace K9Crush.TheSwiper;

public class TheSwiperModel : EventModelDefinition
{
    public override void Configure(EventModelBuilder model)
    {
        model.InChapter("TheSwiper");
        model.Aggregate<Dog>();
        model.Aggregate<MutualMatch>();

        // From chapter 'TheSwiper', actor 'Member'.
        // ⚠ inferred: decides against Dog — its examples give Dog events before it appends; 'Dog' is the subject 2 of its 2 events share.
        model.Command<SwipeOnDog>()
            .TriggeredBy("Discovery Feed", TriggerKind.Human)
            .Against<Dog>().Inferred()
            .Emits<DogLiked>()
            .OnStream<Dog>()
            .Emits<DogPassed>()
            .OnStream<Dog>()
            .LinksToSpecification("SwipeOnDog/a like is recorded", new SpecificationBody
            {
                GivenEvents =
                [
                    new GivenEventDescriptor("DogLiked"),
                ],
                Act = SpecificationActDescriptor.MessageReceived("SwipeOnDog"),
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.EventEmitted("DogLiked"),
                ],
            });

        // From chapter 'TheSwiper', actor 'System'.
        // ⚠ no example says whether it starts the MutualMatch stream, so it is assumed to append to one.
        // ⚠ inferred: decides against MutualMatch — its examples give MutualMatch events before it appends; named for the subject of MutualMatchDetected, its only event.
        model.Automation("DetectMutualMatch")
            .InDomain("Discovery")
            .TriggeredBy("Dog Liked", TriggerKind.MessageHandler)
            .Command<DetectMutualMatch>()
            .Against<MutualMatch>().Inferred()
            .Emits<MutualMatchDetected>()
            .OnStream<MutualMatch>();

        // From chapter 'TheSwiper', actor 'Member'.
        model.View<MatchList>()
            .On<DogLiked>()
            .On<DogPassed>()
            .On<MutualMatchDetected>()
            .LinksToSpecification("MatchList/matches show", new SpecificationBody
            {
                Outcomes =
                [
                    SpecificationOutcomeDescriptor.ReadModel("MatchList", SpecificationReadModelShape.Single, SpecificationMatchMode.Subset),
                ],
            });

        // The fields the board declares, so the model carries them before the code does (jasperfx#1299).
        // Once a type has members, what the code says wins; a field declared here that the code lacks is a hotspot.
        model.Shape<Dog>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<MutualMatch>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<SwipeOnDog>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<DetectMutualMatch>()
            .Field("Id").OfType<Guid>().Identity();

        model.Shape<MatchList>()
            .Field("Id").OfType<Guid>().Identity()
            .Field("DogId").OfType<Guid>()
            .Field("Name").OfType<string>();
    }
}
