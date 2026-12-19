using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api_BuildTech.Controllers.Users
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class UsersController : ControllerBase
    {
        private readonly UsersService _usersService;
        private readonly ILogger<UsersController> _logger;

        public UsersController(UsersService usersService, ILogger<UsersController> logger)
        {
            _usersService = usersService;
            _logger = logger;
        }

        // ── Contexte de l'appelant (jeton : claims posés par TokenService) ──
        private bool EstSuperAdmin
            => User.IsInRole("SuperAdmin")
               || string.Equals(User.FindFirst("is_super_admin")?.Value, "True", StringComparison.OrdinalIgnoreCase);

        private Guid? OrganisationDuJeton
            => Guid.TryParse(User.FindFirst("organisation_id")?.Value, out var g) && g != Guid.Empty ? g : null;

        private Guid? EntrepriseDuJeton
            => Guid.TryParse(User.FindFirst("entreprise_id")?.Value, out var g) && g != Guid.Empty ? g : null;

        /// <summary>null = SuperAdmin (aucune restriction) ; sinon organisation de l'appelant.</summary>
        private Guid? Portee => EstSuperAdmin ? null : OrganisationDuJeton;

        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            try
            {
                if (!EstSuperAdmin && OrganisationDuJeton == null)
                    return Forbid();

                var result = await _usersService.GetAllAsync(Portee);
                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur récupération comptes web");
                return StatusCode(500, new { success = false, message = "Erreur serveur" });
            }
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(Guid id)
        {
            try
            {
                if (!EstSuperAdmin && OrganisationDuJeton == null)
                    return Forbid();

                var user = await _usersService.GetByIdAsync(id, Portee);
                if (user == null)
                    return NotFound(new { success = false, message = "User introuvable" });

                return Ok(new { success = true, data = user });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur récupération compte web {id}");
                return StatusCode(500, new { success = false, message = "Erreur serveur" });
            }
        }

        [HttpPost]
        [Authorize(Roles = "Owner,Manager,SuperAdmin")]
        public async Task<IActionResult> Create([FromBody] CreateUserRequest request)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
                    return BadRequest(new { success = false, message = "Email et Password requis" });

                if (request.Password.Length < 8)
                    return BadRequest(new { success = false, message = "Le mot de passe doit contenir au moins 8 caractères" });

                // ── Organisation cible : celle du jeton ; seul un SuperAdmin peut en désigner une autre ──
                var isSuperAdminCreateur = EstSuperAdmin;
                var idOrganisation = isSuperAdminCreateur
                    ? (request.IdOrganisation ?? OrganisationDuJeton)
                    : OrganisationDuJeton;

                if (idOrganisation == null)
                    return isSuperAdminCreateur
                        ? BadRequest(new { success = false, message = "IdOrganisation requis" })
                        : Forbid();

                // ── Seul un Owner (Proprietaire) ou un SuperAdmin peut créer un compte Proprietaire ──
                var roleDemande = (request.Role ?? string.Empty).Trim();
                if (string.Equals(roleDemande, "Proprietaire", StringComparison.OrdinalIgnoreCase)
                    && !isSuperAdminCreateur && !User.IsInRole("Owner"))
                    return StatusCode(403, new { success = false, message = "Seul un propriétaire peut créer un compte propriétaire" });

                // ── Vérification limite d'abonnement (sauf pour un SuperAdmin créateur) ──
                if (!isSuperAdminCreateur)
                {
                    var (autorise, messageLimite) = await _usersService.VerifierLimiteAbonnementAsync(
                        idOrganisation.Value, request.IdEntreprise ?? EntrepriseDuJeton);

                    if (!autorise)
                        return BadRequest(new { success = false, message = messageLimite });
                }

                var resultat = await _usersService.CreateAsync(request, idOrganisation.Value);

                switch (resultat.Status)
                {
                    case UserOperationStatus.Ok:
                        return CreatedAtAction(nameof(GetById), new { id = resultat.User!.Id },
                            new { success = true, data = resultat.User });
                    case UserOperationStatus.EmailExiste:
                        return Conflict(new { success = false, message = resultat.Message });
                    case UserOperationStatus.RoleInvalide:
                    case UserOperationStatus.OrganisationIntrouvable:
                        return BadRequest(new { success = false, message = resultat.Message });
                    default:
                        return StatusCode(500, new { success = false, message = "Erreur création" });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur création compte web");
                return StatusCode(500, new { success = false, message = "Erreur serveur" });
            }
        }

        [HttpPut("{id}")]
        [Authorize(Roles = "Owner,Manager,SuperAdmin")]
        public async Task<IActionResult> Update(Guid id, [FromBody] UpdateUserRequest request)
        {
            try
            {
                if (!EstSuperAdmin && OrganisationDuJeton == null)
                    return Forbid();

                if (string.Equals((request.Role ?? string.Empty).Trim(), "Proprietaire", StringComparison.OrdinalIgnoreCase)
                    && !EstSuperAdmin && !User.IsInRole("Owner"))
                    return StatusCode(403, new { success = false, message = "Seul un propriétaire peut attribuer le rôle propriétaire" });

                var resultat = await _usersService.UpdateAsync(id, request, Portee);

                switch (resultat.Status)
                {
                    case UserOperationStatus.Ok:
                        return Ok(new { success = true, data = resultat.User });
                    case UserOperationStatus.NotFound:
                        return NotFound(new { success = false, message = "User introuvable" });
                    case UserOperationStatus.EmailExiste:
                        return Conflict(new { success = false, message = resultat.Message });
                    case UserOperationStatus.RoleInvalide:
                        return BadRequest(new { success = false, message = resultat.Message });
                    default:
                        return StatusCode(500, new { success = false, message = "Erreur serveur" });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur mise à jour compte web {id}");
                return StatusCode(500, new { success = false, message = "Erreur serveur" });
            }
        }

        [HttpDelete("{id}")]
        [Authorize(Roles = "Owner,SuperAdmin")]
        public async Task<IActionResult> Delete(Guid id)
        {
            try
            {
                if (!EstSuperAdmin && OrganisationDuJeton == null)
                    return Forbid();

                var success = await _usersService.DeleteAsync(id, Portee);
                if (!success)
                    return NotFound(new { success = false, message = "User introuvable" });

                return Ok(new { success = true, message = "User désactivé" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur désactivation compte web {id}");
                return StatusCode(500, new { success = false, message = "Erreur serveur" });
            }
        }
    }
}