using MediatR;

namespace DunckOps.Application.Commands;

public sealed record UpdateThemeCommand(float? Hue, float? Saturation) : IRequest;
