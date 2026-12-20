using BarretApi.Core.Models;

namespace BarretApi.Core.Interfaces;

public interface ISocialCardGenerator
{
	ImageData Generate(SocialCardCommand command);
}
