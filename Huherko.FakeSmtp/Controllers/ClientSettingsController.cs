using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using NSwag.Annotations;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ClientSettingsController : Controller
    {
        private readonly IOptions<ClientOptions> clientOptions;

        public ClientSettingsController(IOptions<ClientOptions> clientOptions)
        {
            this.clientOptions = clientOptions;
        }

        /// <summary>
        /// Gets client settings for the Huherko FakeSMTP UI.
        /// </summary>
        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ClientSettings), Description = "")]
        public ApiModel.ClientSettings Get()
        {
            var clientProps = clientOptions.Value;
            return new ApiModel.ClientSettings
            {
                PageSize = clientProps.PageSize,
                AutoViewNewMessages = clientProps.AutoViewNewMessages,
                DarkMode = clientProps.DarkMode,
                InvertPreviewInDarkMode = clientProps.InvertPreviewInDarkMode
            };
        }
    }
}