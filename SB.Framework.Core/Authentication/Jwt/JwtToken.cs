using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using SB.Framework.Core.Util;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace SB.Framework.Core.Authentication.Jwt
{
    public class JwtToken
    {
        private readonly IConfiguration _configuration;
        public JwtToken(IConfiguration configuration)
        {
            _configuration = configuration;
        }



        /// <summary>
        /// 解析配置节：scheme 名与配置键名已解耦（如 scheme "JwtApp"、配置键可能是旧名 "JwtApi"）。
        /// 找不到时回退旧名，找不到 Key 时抛明确异常。
        /// </summary>
        private IConfigurationSection ResolveConfig(string jwtConfigKey)
        {
            var section = _configuration.GetSection(jwtConfigKey);
            if (!string.IsNullOrEmpty(section.GetSection("Key").Value))
                return section;

            // 过渡期兼容：JwtApp ↔ JwtApi 旧键名
            var legacy = jwtConfigKey switch
            {
                "JwtApp" => "JwtApi",
                "JwtApi" => "JwtApp",
                _ => null,
            };
            if (legacy != null)
            {
                var fallback = _configuration.GetSection(legacy);
                if (!string.IsNullOrEmpty(fallback.GetSection("Key").Value))
                    return fallback;
            }
            return section;
        }

        public string CreateToken(string jwtConfigKey, List<Claim> claims)
        {
            IConfigurationSection jwtConfig = ResolveConfig(jwtConfigKey);

            string key = jwtConfig.GetSection("Key").Value
                ?? throw new InvalidOperationException($"JWT 配置缺少 {jwtConfigKey}:Key");
            string issuer = jwtConfig.GetSection("Issuer").Value ?? "";
            string audience = jwtConfig.GetSection("Audience").Value ?? "";
            string expiresStr = jwtConfig.GetSection("Expires").Value ?? "";

            if (!int.TryParse(expiresStr, out int expires))
            {
                expires = 120;
            }

            var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));



            var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);


            var Sectoken = new JwtSecurityToken(
                issuer,
                audience,
                claims,
                expires: AppTime.UtcNow.AddMinutes(expires),
                signingCredentials: credentials
              );

            var token = new JwtSecurityTokenHandler().WriteToken(Sectoken);

            return token;
        }

        public ClaimsPrincipal DecryptToken(string jwtConfigKey, string token)
        {
            IConfigurationSection jwtConfig = ResolveConfig(jwtConfigKey);

            string key = jwtConfig.GetSection("Key").Value
                ?? throw new InvalidOperationException($"JWT 配置缺少 {jwtConfigKey}:Key");
            string issuer = jwtConfig.GetSection("Issuer").Value ?? "";
            string audience = jwtConfig.GetSection("Audience").Value ?? "";

            var handler = new JwtSecurityTokenHandler();

            //var jwtToken = handler.ReadJwtToken(token);

            var param = new TokenValidationParameters()
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = issuer,
                ValidAudience = audience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
            };

            return handler.ValidateToken(token, param, out SecurityToken validatedToken); ;
        }
    }
}

