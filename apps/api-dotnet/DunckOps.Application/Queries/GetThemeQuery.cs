using MediatR;

namespace DunckOps.Application.Queries;

public sealed record ThemeDto(float? Hue, float? Saturation);

public sealed record GetThemeQuery() : IRequest<ThemeDto>;
