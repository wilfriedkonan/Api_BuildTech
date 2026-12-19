using Api_BuildTech.Services;
using Microsoft.Data.SqlClient;

namespace Api_BuildTech.Controllers.Users
{
    /// <summary>
    /// Gestion des comptes WEB (table COMPTES_WEB, comptes d'organisation, mots de passe BCrypt).
    /// UTILISATEURS (comptes de caisse) n'est plus utilisée ici : elle ne sert qu'à la synchronisation.
    ///
    /// Portée : <c>idOrganisation</c> non null = le compte appelant ne voit/modifie que SON organisation
    /// (et jamais les comptes SuperAdmin) ; null = SuperAdmin, aucune restriction.
    /// </summary>
    public class UsersService : DatabaseService
    {
        public static readonly string[] RolesWeb = { "Proprietaire", "Administrateur", "Gestionnaire", "Lecteur" };

        private const string SelectCompte = @"
            SELECT c.Id, c.Email, c.Nom, c.Prenom, c.IdOrganisation, c.IdRole, c.[Role],
                   c.IsSuperAdmin, c.EstActif, c.DerniereConnexion, c.CreatedDate,
                   o.Designation AS NomOrganisation, r.Name AS RoleName
            FROM COMPTES_WEB c
            LEFT JOIN ORGANISATION o ON c.IdOrganisation = o.Id
            LEFT JOIN ROLES r ON c.IdRole = r.Id";

        public UsersService(
            string connectionString,
            ILogger<UsersService> logger,
            IHttpContextAccessor httpContextAccessor)
            : base(connectionString, logger, httpContextAccessor)
        {
        }

        // ====================================================================
        // LECTURE
        // ====================================================================

        public async Task<UserListResponse> GetAllAsync(Guid? idOrganisation)
        {
            var result = new UserListResponse { Success = true };

            try
            {
                using var conn = await GetConnectionAsync();

                using var cmd = new SqlCommand($@"
                    {SelectCompte}
                    WHERE c.EstActif = 1
                      AND (@IdOrganisation IS NULL OR (c.IdOrganisation = @IdOrganisation AND c.IsSuperAdmin = 0))
                    ORDER BY c.CreatedDate DESC", conn);

                AddParameter(cmd, "@IdOrganisation", idOrganisation);

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    result.Users.Add(MapToDto(reader));

                result.Total = result.Users.Count;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur récupération comptes web");
                result.Success = false;
            }

            return result;
        }

        public async Task<UserDto?> GetByIdAsync(Guid id, Guid? idOrganisation)
        {
            try
            {
                using var conn = await GetConnectionAsync();
                return await GetByIdAsync(conn, id, idOrganisation);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur récupération compte web {Id}", id);
                return null;
            }
        }

        private async Task<UserDto?> GetByIdAsync(SqlConnection conn, Guid id, Guid? idOrganisation)
        {
            using var cmd = new SqlCommand($@"
                {SelectCompte}
                WHERE c.Id = @Id
                  AND (@IdOrganisation IS NULL OR (c.IdOrganisation = @IdOrganisation AND c.IsSuperAdmin = 0))", conn);

            cmd.Parameters.AddWithValue("@Id", id);
            AddParameter(cmd, "@IdOrganisation", idOrganisation);

            using var reader = await cmd.ExecuteReaderAsync();
            return await reader.ReadAsync() ? MapToDto(reader) : null;
        }

        // ====================================================================
        // CRÉATION
        // ====================================================================

        /// <param name="idOrganisation">Organisation du nouveau compte (déjà déterminée par le contrôleur).</param>
        public async Task<UserOperationResult> CreateAsync(CreateUserRequest request, Guid idOrganisation)
        {
            try
            {
                using var conn = await GetConnectionAsync();

                var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();

                if (!await OrganisationExisteAsync(conn, idOrganisation))
                    return Echec(UserOperationStatus.OrganisationIntrouvable, "Organisation introuvable.");

                var roles = await ResoudreRolesAsync(conn, request.Role, request.IdRole);
                if (roles.Erreur != null)
                    return Echec(UserOperationStatus.RoleInvalide, roles.Erreur);

                if (await EmailExisteAsync(conn, email, null))
                    return Echec(UserOperationStatus.EmailExiste, "Cet email est déjà utilisé.");

                var newId = Guid.NewGuid();
                var hash = BCrypt.Net.BCrypt.HashPassword(request.Password, 12);

                using (var cmd = new SqlCommand(@"
                    INSERT INTO COMPTES_WEB (
                        Id, IdOrganisation, Email, MotPasseHash, Nom, Prenom, [Role],
                        EstActif, IsSuperAdmin, IdRole, CreatedDate
                    )
                    VALUES (
                        @Id, @IdOrganisation, @Email, @MotPasseHash, @Nom, @Prenom, @Role,
                        1, 0, @IdRole, GETUTCDATE()
                    )", conn))
                {
                    cmd.Parameters.AddWithValue("@Id", newId);
                    cmd.Parameters.AddWithValue("@IdOrganisation", idOrganisation);
                    cmd.Parameters.AddWithValue("@Email", email);
                    cmd.Parameters.AddWithValue("@MotPasseHash", hash);
                    AddParameter(cmd, "@Nom", request.Nom);
                    AddParameter(cmd, "@Prenom", request.Prenom);
                    cmd.Parameters.AddWithValue("@Role", roles.Role!);
                    AddParameter(cmd, "@IdRole", roles.IdRole);

                    await cmd.ExecuteNonQueryAsync();
                }

                _logger.LogInformation("Compte web créé: {Id} (organisation {Org}, rôle {Role})", newId, idOrganisation, roles.Role);

                return new UserOperationResult { Status = UserOperationStatus.Ok, User = await GetByIdAsync(conn, newId, null) };
            }
            catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
            {
                // Course critique sur l'index unique UX_COMPTES_WEB_Email
                return Echec(UserOperationStatus.EmailExiste, "Cet email est déjà utilisé.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur création compte web");
                return Echec(UserOperationStatus.Erreur, "Erreur création");
            }
        }

        // ====================================================================
        // MISE À JOUR / DÉSACTIVATION
        // ====================================================================

        public async Task<UserOperationResult> UpdateAsync(Guid id, UpdateUserRequest request, Guid? idOrganisation)
        {
            try
            {
                using var conn = await GetConnectionAsync();

                if (await GetByIdAsync(conn, id, idOrganisation) == null)
                    return Echec(UserOperationStatus.NotFound, "User introuvable");

                string? email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim().ToLowerInvariant();
                if (email != null && await EmailExisteAsync(conn, email, id))
                    return Echec(UserOperationStatus.EmailExiste, "Cet email est déjà utilisé.");

                string? role = null;
                Guid? idRole = null;
                if (!string.IsNullOrWhiteSpace(request.Role) || request.IdRole.HasValue)
                {
                    var roles = await ResoudreRolesAsync(conn, request.Role, request.IdRole);
                    if (roles.Erreur != null)
                        return Echec(UserOperationStatus.RoleInvalide, roles.Erreur);
                    role = roles.Role;
                    idRole = roles.IdRole;
                }

                using (var cmd = new SqlCommand(@"
                    UPDATE COMPTES_WEB
                    SET Email = COALESCE(@Email, Email),
                        Nom = COALESCE(@Nom, Nom),
                        Prenom = COALESCE(@Prenom, Prenom),
                        [Role] = COALESCE(@Role, [Role]),
                        IdRole = COALESCE(@IdRole, IdRole),
                        EstActif = COALESCE(@IsActive, EstActif),
                        UpdatedDate = GETUTCDATE()
                    WHERE Id = @Id
                      AND (@IdOrganisation IS NULL OR (IdOrganisation = @IdOrganisation AND IsSuperAdmin = 0))", conn))
                {
                    cmd.Parameters.AddWithValue("@Id", id);
                    AddParameter(cmd, "@Email", email);
                    AddParameter(cmd, "@Nom", request.Nom);
                    AddParameter(cmd, "@Prenom", request.Prenom);
                    AddParameter(cmd, "@Role", role);
                    AddParameter(cmd, "@IdRole", idRole);
                    AddParameter(cmd, "@IsActive", request.IsActive);
                    AddParameter(cmd, "@IdOrganisation", idOrganisation);

                    await cmd.ExecuteNonQueryAsync();
                }

                _logger.LogInformation("Compte web mis à jour: {Id}", id);

                return new UserOperationResult { Status = UserOperationStatus.Ok, User = await GetByIdAsync(conn, id, idOrganisation) };
            }
            catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
            {
                return Echec(UserOperationStatus.EmailExiste, "Cet email est déjà utilisé.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur mise à jour compte web {Id}", id);
                return Echec(UserOperationStatus.Erreur, "Erreur mise à jour");
            }
        }

        /// <summary>Désactivation logique (EstActif = 0). Retourne false si le compte n'existe pas dans la portée de l'appelant.</summary>
        public async Task<bool> DeleteAsync(Guid id, Guid? idOrganisation)
        {
            try
            {
                using var conn = await GetConnectionAsync();

                using var cmd = new SqlCommand(@"
                    UPDATE COMPTES_WEB
                    SET EstActif = 0, UpdatedDate = GETUTCDATE()
                    WHERE Id = @Id
                      AND (@IdOrganisation IS NULL OR (IdOrganisation = @IdOrganisation AND IsSuperAdmin = 0))", conn);

                cmd.Parameters.AddWithValue("@Id", id);
                AddParameter(cmd, "@IdOrganisation", idOrganisation);

                var lignes = await cmd.ExecuteNonQueryAsync();
                if (lignes > 0)
                    _logger.LogInformation("Compte web désactivé: {Id}", id);

                return lignes > 0;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur désactivation compte web {Id}", id);
                return false;
            }
        }

        // ====================================================================
        // LIMITE D'ABONNEMENT
        // ====================================================================

        /// <summary>
        /// Plan de l'ENTREPRISE indiquée (les abonnements sont par entreprise) ; comptes web actifs comptés
        /// au niveau de l'ORGANISATION (un compte web n'appartient plus à une seule entreprise).
        /// </summary>
        public async Task<(bool Autorise, string? Message)> VerifierLimiteAbonnementAsync(Guid idOrganisation, Guid? idEntreprise)
        {
            try
            {
                if (idEntreprise == null || idEntreprise == Guid.Empty)
                    return (false, "Entreprise introuvable pour contrôler l'abonnement.");

                using var conn = await GetConnectionAsync();

                // L'entreprise doit appartenir à l'organisation (empêche d'utiliser le plan d'une autre).
                using (var cmdOrg = new SqlCommand(
                    "SELECT COUNT(*) FROM ENTREPRISE WHERE Id = @IdEntreprise AND IdOrganisation = @IdOrganisation", conn))
                {
                    cmdOrg.Parameters.AddWithValue("@IdEntreprise", idEntreprise.Value);
                    cmdOrg.Parameters.AddWithValue("@IdOrganisation", idOrganisation);
                    if ((int)await cmdOrg.ExecuteScalarAsync() == 0)
                        return (false, "Cette entreprise n'appartient pas à l'organisation.");
                }

                int maxUsers;
                string planName;

                using (var cmdPlan = new SqlCommand(@"
                    SELECT TOP 1 p.MaxUsers, p.Name
                    FROM SUBSCRIPTIONS s
                    INNER JOIN PLANS p ON s.IdPlan = p.Id
                    WHERE s.IdEntreprise = @IdEntreprise
                      AND s.Status = 'Active'
                      AND s.StartDate <= GETUTCDATE()
                      AND s.EndDate >= GETUTCDATE()
                      AND p.IsActive = 1
                    ORDER BY s.StartDate DESC", conn))
                {
                    cmdPlan.Parameters.AddWithValue("@IdEntreprise", idEntreprise.Value);

                    using var reader = await cmdPlan.ExecuteReaderAsync();
                    if (!await reader.ReadAsync())
                        return (false, "Aucun abonnement actif trouvé pour cette entreprise. Veuillez souscrire à un plan avant de créer un utilisateur.");

                    maxUsers = reader.GetInt32(0);
                    planName = reader.GetString(1);
                }

                int currentCount;
                using (var cmdCount = new SqlCommand(@"
                    SELECT COUNT(*)
                    FROM COMPTES_WEB
                    WHERE IdOrganisation = @IdOrganisation
                      AND EstActif = 1", conn))
                {
                    cmdCount.Parameters.AddWithValue("@IdOrganisation", idOrganisation);
                    currentCount = (int)await cmdCount.ExecuteScalarAsync();
                }

                if (currentCount >= maxUsers)
                    return (false, $"Limite de {maxUsers} utilisateurs atteinte pour le plan \"{planName}\". Veuillez mettre à niveau votre abonnement.");

                return (true, null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur vérification limite abonnement (organisation {Org}, entreprise {Ent})", idOrganisation, idEntreprise);
                // En cas d'erreur technique, on bloque par prudence plutôt que de laisser passer
                return (false, "Impossible de vérifier l'abonnement actuellement. Réessayez.");
            }
        }

        // ====================================================================
        // OUTILS
        // ====================================================================

        private static UserOperationResult Echec(UserOperationStatus status, string message)
            => new() { Status = status, Message = message };

        private static async Task<bool> OrganisationExisteAsync(SqlConnection conn, Guid idOrganisation)
        {
            using var cmd = new SqlCommand("SELECT COUNT(*) FROM ORGANISATION WHERE Id = @Id", conn);
            cmd.Parameters.AddWithValue("@Id", idOrganisation);
            return (int)await cmd.ExecuteScalarAsync() > 0;
        }

        private static async Task<bool> EmailExisteAsync(SqlConnection conn, string email, Guid? sauf)
        {
            using var cmd = new SqlCommand(
                "SELECT COUNT(*) FROM COMPTES_WEB WHERE Email = @Email AND (@Sauf IS NULL OR Id <> @Sauf)", conn);
            cmd.Parameters.AddWithValue("@Email", email);
            cmd.Parameters.Add("@Sauf", System.Data.SqlDbType.UniqueIdentifier).Value = (object?)sauf ?? DBNull.Value;
            return (int)await cmd.ExecuteScalarAsync() > 0;
        }

        /// <summary>
        /// Détermine le couple (rôle web COMPTES_WEB.Role, rôle historique COMPTES_WEB.IdRole). Les 4 rôles ROLES existants
        /// (Owner, Manager, Cashier, Waiter) ne sont jamais modifiés ni créés ici.
        ///   Proprietaire -> Owner | Administrateur, Gestionnaire -> Manager | Lecteur -> aucun
        ///   Owner -> Proprietaire | Manager -> Gestionnaire | Cashier, Waiter, autres -> Lecteur
        /// </summary>
        private static async Task<(string? Role, Guid? IdRole, string? Erreur)> ResoudreRolesAsync(
            SqlConnection conn, string? roleWeb, Guid? idRole)
        {
            string? role = string.IsNullOrWhiteSpace(roleWeb) ? null : roleWeb.Trim();

            if (role != null)
            {
                role = RolesWeb.FirstOrDefault(r => string.Equals(r, role, StringComparison.OrdinalIgnoreCase));
                if (role == null)
                    return (null, null, "Rôle invalide. Valeurs acceptées : " + string.Join(", ", RolesWeb) + ".");
            }

            string? nomRole = null;
            if (idRole.HasValue)
            {
                using var cmd = new SqlCommand("SELECT Name FROM ROLES WHERE Id = @Id", conn);
                cmd.Parameters.AddWithValue("@Id", idRole.Value);
                nomRole = (await cmd.ExecuteScalarAsync()) as string;
                if (nomRole == null)
                    return (null, null, "IdRole introuvable.");
            }

            if (role == null)
            {
                role = nomRole switch
                {
                    "Owner" => "Proprietaire",
                    "Manager" => "Gestionnaire",
                    _ => "Lecteur"
                };
            }

            if (!idRole.HasValue)
            {
                string? nomHistorique = role switch
                {
                    "Proprietaire" => "Owner",
                    "Administrateur" or "Gestionnaire" => "Manager",
                    _ => null
                };

                if (nomHistorique != null)
                {
                    using var cmd = new SqlCommand("SELECT TOP 1 Id FROM ROLES WHERE Name = @Name", conn);
                    cmd.Parameters.AddWithValue("@Name", nomHistorique);
                    var valeur = await cmd.ExecuteScalarAsync();
                    if (valeur is Guid g) idRole = g;
                }
            }

            return (role, idRole, null);
        }

        private UserDto MapToDto(SqlDataReader reader)
        {
            return new UserDto
            {
                Id = reader.GetGuid(reader.GetOrdinal("Id")),
                Email = reader.GetString(reader.GetOrdinal("Email")),
                Nom = ReadNullableString(reader, "Nom"),
                Prenom = ReadNullableString(reader, "Prenom"),
                IdOrganisation = reader.GetGuid(reader.GetOrdinal("IdOrganisation")),
                NomOrganisation = ReadNullableString(reader, "NomOrganisation"),
                Role = ReadNullableString(reader, "Role"),
                IdRole = ReadNullableGuid(reader, "IdRole"),
                RoleName = ReadNullableString(reader, "RoleName"),
                IsSuperAdmin = reader.GetBoolean(reader.GetOrdinal("IsSuperAdmin")),
                IsActive = reader.GetBoolean(reader.GetOrdinal("EstActif")),
                LastLoginAt = ReadNullableDateTime(reader, "DerniereConnexion"),
                CreatedAt = reader.GetDateTime(reader.GetOrdinal("CreatedDate"))
            };
        }
    }
}