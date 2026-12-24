using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.ApiModel;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Returns information about the version of Huherko FakeSMTP
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [UseEtagFilter]
    [Authorize]
    public class VersionController : Controller
    {
        /// <summary>
        /// Gets version infomation about Huherko FakeSMTP.
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        public ActionResult<VersionInfo> Get()
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString();
            var infoVersion = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return new VersionInfo { Version = version, InfoVersion = infoVersion };
        }
    }
}