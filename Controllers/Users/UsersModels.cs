namespace Api_BuildTech.Controllers.Users
{
    /// <summary>Compte web (table COMPTES_WEB) tel qu'exposé par l'API.</summary>
    public class UserDto
    {
        public Guid Id { get; set; }
        public string Email { get; set; } = string.Empty;
        public string? Nom { get; set; }
        public string? Prenom { get; set; }
        public Guid IdOrganisation { get; set; }
        public string? NomOrganisation { get; set; }
        /// <summary>Rôle web : Proprietaire | Administrateur | Gestionnaire | Lecteur (COMPTES_WEB.Role).</summary>
        public string? Role { get; set; }
        /// <summary>Rôle historique (ROLES.Id) : Owner / Manager / Cashier / Waiter (COMPTES_WEB.IdRole).</summary>
        public Guid? IdRole { get; set; }
        public string? RoleName { get; set; }
        public bool IsSuperAdmin { get; set; }
        public bool IsActive { get; set; }
        public DateTime? LastLoginAt { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class CreateUserRequest
    {
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string? Nom { get; set; }
        public string? Prenom { get; set; }

        /// <summary>Organisation du nouveau compte. IGNORÉ sauf pour un SuperAdmin : sinon c'est l'organisation du jeton qui s'applique.</summary>
        public Guid? IdOrganisation { get; set; }

        /// <summary>
        /// Entreprise dont l'abonnement sert à contrôler la limite d'utilisateurs (doit appartenir à l'organisation).
        /// Facultatif : par défaut, l'entreprise active du jeton.
        /// </summary>
        public Guid? IdEntreprise { get; set; }

        /// <summary>Proprietaire | Administrateur | Gestionnaire | Lecteur. Si absent, déduit de IdRole, sinon Lecteur.</summary>
        public string? Role { get; set; }

        /// <summary>Rôle historique ROLES.Id (Owner, Manager...). Si absent, déduit de Role.</summary>
        public Guid? IdRole { get; set; }
    }

    public class UpdateUserRequest
    {
        public string? Email { get; set; }
        public string? Nom { get; set; }
        public string? Prenom { get; set; }
        public string? Role { get; set; }
        public Guid? IdRole { get; set; }
        public bool? IsActive { get; set; }
    }

    public class UserListResponse
    {
        public bool Success { get; set; }
        public int Total { get; set; }
        public List<UserDto> Users { get; set; } = new();
    }

    public enum UserOperationStatus
    {
        Ok,
        NotFound,
        EmailExiste,
        RoleInvalide,
        OrganisationIntrouvable,
        Erreur
    }

    /// <summary>Résultat d'une création / mise à jour de compte web (permet au contrôleur de répondre 404 / 409 / 400 précisément).</summary>
    public class UserOperationResult
    {
        public UserOperationStatus Status { get; set; } = UserOperationStatus.Ok;
        public string? Message { get; set; }
        public UserDto? User { get; set; }
    }
}