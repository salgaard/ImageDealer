using Microsoft.AspNetCore.Http;

namespace S3UrlServer.Services
{
    public interface IUserContext
    {
        int CustomerId { get; }
        int ProductionLineId { get; }
        bool HasClaims { get; }
    }

    public class UserContext : IUserContext
    {
        public UserContext(IHttpContextAccessor accessor)
        {
            var user = accessor.HttpContext?.User;

            if (user != null && user.Identity?.IsAuthenticated == true)
            {
                if (int.TryParse(user.FindFirst("production_line_id")?.Value, out var lineId))
                {
                    ProductionLineId = lineId;
                }

                if (int.TryParse(user.FindFirst("customer_id")?.Value, out var custId))
                {
                    CustomerId = custId;
                }
            }

            HasClaims = ProductionLineId != 0 && CustomerId != 0;
        }

        public int ProductionLineId { get; private set; }
        public int CustomerId { get; private set; }
        public bool HasClaims { get; private set; }
    }

}
