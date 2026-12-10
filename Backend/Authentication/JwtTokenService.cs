using System;
using System.Collections.Generic;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using GamingCafe.Api.Models;

namespace GamingCafe.Api.Authentication;

public interface IJwtTokenService
{
    int UserTokenExpiryMinutes { get; }
    int RefreshTokenExpiryDays { get; }
    string GenerateUserToken(User user, IEnumerable<string> roles, IEnumerable<string> permissions);
    string GenerateDeviceToken(Device device, string thumbprint);
    ClaimsPrincipal? ValidateToken(string token);
}

public class JwtTokenService : IJwtTokenService
{
    private readonly IConfiguration _config;
    private readonly byte[] _key;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly int _userExpiryMinutes;
    private readonly int _deviceExpiryMinutes;
    private readonly int _refreshExpiryDays;

    public int UserTokenExpiryMinutes => _userExpiryMinutes;
    public int RefreshTokenExpiryDays => _refreshExpiryDays;

    public JwtTokenService(IConfiguration config)
    {
        _config = config;
        var secret = _config["Jwt:SecretKey"] ?? "GamingCafeSuperSecureDefaultKey_AtLeast32BytesLong!";
        _key = Encoding.UTF8.GetBytes(secret);
        _issuer = _config["Jwt:Issuer"] ?? "GamingCafeServer";
        _audience = _config["Jwt:Audience"] ?? "GamingCafeClients";
        _userExpiryMinutes = int.TryParse(_config["Jwt:UserTokenExpiryMinutes"], out var u) ? u : 30;
        _deviceExpiryMinutes = int.TryParse(_config["Jwt:DeviceTokenExpiryMinutes"], out var d) ? d : 60;
        _refreshExpiryDays = int.TryParse(_config["Jwt:RefreshTokenExpiryDays"], out var r) && r > 0 ? r : 7;
    }

    public string GenerateUserToken(User user, IEnumerable<string> roles, IEnumerable<string> permissions)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.UniqueName, user.Username),
            new(ClaimTypes.Name, user.Username),
            new("token_type", "user"),
            new("security_revision", user.SecurityRevision.ToString(CultureInfo.InvariantCulture)),
            new("token_version", user.TokenVersion.ToString(CultureInfo.InvariantCulture)),
            new("branch_id", user.BranchId.ToString("D"))
        };

        if (!string.IsNullOrEmpty(user.Email))
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Email, user.Email));
        }

        foreach (var role in roles)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        foreach (var perm in permissions)
        {
            claims.Add(new Claim("permission", perm));
        }

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddMinutes(_userExpiryMinutes),
            Issuer = _issuer,
            Audience = _audience,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_key), SecurityAlgorithms.HmacSha256Signature)
        };

        var tokenHandler = new JwtSecurityTokenHandler();
        var token = tokenHandler.CreateToken(tokenDescriptor);
        return tokenHandler.WriteToken(token);
    }

    public string GenerateDeviceToken(Device device, string thumbprint)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, device.Id.ToString()),
            new("device_id", device.Id.ToString()),
            new("device_code", device.DeviceCode),
            new("thumbprint", thumbprint),
            new(ClaimTypes.Role, "Device"),
            new("token_type", "device")
        };

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddMinutes(_deviceExpiryMinutes),
            Issuer = _issuer,
            Audience = _audience,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_key), SecurityAlgorithms.HmacSha256Signature)
        };

        var tokenHandler = new JwtSecurityTokenHandler();
        var token = tokenHandler.CreateToken(tokenDescriptor);
        return tokenHandler.WriteToken(token);
    }

    public ClaimsPrincipal? ValidateToken(string token)
    {
        var tokenHandler = new JwtSecurityTokenHandler();
        try
        {
            var principal = tokenHandler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(_key),
                ValidateIssuer = true,
                ValidIssuer = _issuer,
                ValidateAudience = true,
                ValidAudience = _audience,
                ClockSkew = TimeSpan.FromSeconds(30)
            }, out _);

            return principal;
        }
        catch
        {
            return null;
        }
    }
}
