// Imported from an event model by `bobcat import-event-model`.
//
// A stub has only the fields the model names, typed from what it declares or from its
// example values, plus an Id where the model names no identity. Add the rest as the
// behaviour takes shape. Nothing regenerates this file, so your edits are safe.

using System;

namespace Clinic.Visits;

/// <summary>
/// the command of RegisterClinician.
/// </summary>
public record RegisterClinician(ClinicianId ClinicianId, string Name);

/// <summary>
/// emitted by RegisterClinician.
/// </summary>
public record ClinicianRegistered(ClinicianId ClinicianId, string Name);
