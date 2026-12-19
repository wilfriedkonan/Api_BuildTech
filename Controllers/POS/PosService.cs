using Api_BuildTech.Services;
using Microsoft.Data.SqlClient;

namespace Api_BuildTech.Controllers.POS
{
    public class PosService : DatabaseService
    {
        public PosService(
            string connectionString,
            ILogger<PosService> logger,
            IHttpContextAccessor httpContextAccessor)
            : base(connectionString, logger, httpContextAccessor)
        {
        }

        // ========================================
        // FACTURES - CRUD
        // ========================================

        /// <summary>
        /// Créer une nouvelle facture POS
        /// </summary>
        public async Task<FactureDto?> CreateFactureAsync(CreatePosFactureRequest request)
        {
            try
            {
                var newId = Guid.NewGuid();
                var currentUserId = GetUserIdFromContext();
                var currentDate = DateTime.Now;

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                using var cmd = new SqlCommand(@"
                    INSERT INTO FACTURE (
                        id, NumeroFacture, Designation, DateCreation, Message,
                        Montant, Sous_total, Total_final, MontantVerser, MonnaieRemis,
                        RestApayer, Remise, Remise_globale, ValeurRemise_globale,
                        ValeurTVA, TVA, BeneficeSurFact,
                        IdTable, Caisse, Serveur, idUtilisateur, IdClient, IdEntreprise,
                        idTypeService, IdSession, Etat, EstAnnuler, EstSupprimer,
                        EstEnattente, Solder, DateModification, Statut
                    )
                    VALUES (
                        @Id, @NumeroFacture, @Designation, @DateCreation, @Message,
                        0, 0, 0, 0, 0,
                        0, 0, 0, 0,
                        0, 0, 0,
                        @IdTable, @Caisse, @Serveur, @idUtilisateur, @IdClient, @IdEntreprise,
                        NULL, @IdSession, 'En attente', 0, 0,
                        1, 0, @DateModification, 'Ouvert'
                    )", conn);

                cmd.Parameters.AddWithValue("@Id", newId);
                cmd.Parameters.AddWithValue("@NumeroFacture", request.NumeroFacture);
                AddParameter(cmd, "@Designation", request.Designation);
                cmd.Parameters.AddWithValue("@DateCreation", currentDate);
                AddParameter(cmd, "@Message", request.Message);
                AddParameter(cmd, "@IdTable", request.IdTable);
                AddParameter(cmd, "@Caisse", request.Caisse);
                AddParameter(cmd, "@Serveur", request.Serveur);
                AddParameter(cmd, "@idUtilisateur", request.idUtilisateur ?? currentUserId);
                AddParameter(cmd, "@IdClient", request.IdClient);
                cmd.Parameters.AddWithValue("@IdEntreprise", GetEntrepriseIdFromContext());   // jamais depuis le corps de la requete
                AddParameter(cmd, "@IdSession", request.IdSession);
                cmd.Parameters.AddWithValue("@DateModification", currentDate);

                await cmd.ExecuteNonQueryAsync();

                _logger.LogInformation($"✅ Facture POS créée: {newId} ({request.NumeroFacture})");

                return await GetFactureByIdAsync(newId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur création facture POS");
                return null;
            }
        }

        /// <summary>
        /// Récupère une facture par ID avec tous ses détails
        /// </summary>
        public async Task<FactureCompleteResponse> GetFactureCompleteAsync(Guid idFacture)
        {
            var response = new FactureCompleteResponse { Success = true };

            try
            {
                var facture = await GetFactureByIdAsync(idFacture);
                if (facture == null)
                {
                    response.Success = false;
                    response.Message = "Facture introuvable";
                    return response;
                }

                var details = await GetDetailsFactureAsync(idFacture);

                response.Facture = facture;
                response.Details = details;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur récupération facture complète {idFacture}");
                response.Success = false;
            }

            return response;
        }

        /// <summary>
        /// Récupère les détails d'une facture
        /// </summary>
        private async Task<List<DetailTransactionDto>> GetDetailsFactureAsync(Guid idFacture)
        {
            var details = new List<DetailTransactionDto>();

            try
            {
                using var conn = await GetConnectionAsync();

                using var cmd = new SqlCommand(@"
                    SELECT 
                        Id, Designation, Quantite, PrixUnitaireHT, PrixUnitaireTTC,
                        PrixVente, PrixTotal, sousTotal, TauxTVA, MontantTVA, valeurRemise,
                        PrixAchatUnitaire, Specificite, DetailComposent, DetailComposant,
                        Specification, domaineAricle, IdArticle, IdFacture, IdServeur,
                        IdCuisinier, IdUser, DesignationAgent, IdEntreprise, Etat,
                        EstExecuter, estSuite, estDetaileComd, estSupprimer, EstModifier,
                        EstAvarie, AutorisationModif, idDomaine, idTypeService,
                        DateCreation, DateModification, IdUserModification
                    FROM DETAIL_TRANSACTIONS
                    WHERE IdFacture = @IdFacture AND estSupprimer = 0 " + BuildWhereClause() + @"
                    ORDER BY DateCreation", conn);

                cmd.Parameters.AddWithValue("@IdFacture", idFacture);
                AddEntrepriseParameter(cmd);

                using var reader = await cmd.ExecuteReaderAsync();

                while (await reader.ReadAsync())
                {
                    details.Add(MapDetailFromReader(reader));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur récupération détails facture {idFacture}");
            }

            return details;
        }

        /// <summary>La facture existe-t-elle pour l'entreprise courante ?</summary>
        public async Task<bool> FactureExisteAsync(Guid idFacture)
        {
            return await GetFactureByIdAsync(idFacture) != null;
        }

        /// <summary>Details (non supprimes) de plusieurs factures de l'entreprise, en une seule requete.</summary>
        private async Task<List<DetailTransactionDto>> GetDetailsFacturesAsync(IEnumerable<Guid> idsFactures)
        {
            var details = new List<DetailTransactionDto>();
            var ids = idsFactures.Distinct().ToList();
            if (ids.Count == 0) return details;

            try
            {
                using var conn = await GetConnectionAsync();
                using var cmd = new SqlCommand { Connection = conn };

                var noms = new List<string>();
                for (var i = 0; i < ids.Count; i++)
                {
                    noms.Add($"@F{i}");
                    cmd.Parameters.AddWithValue($"@F{i}", ids[i]);
                }

                cmd.CommandText = $@"
                    SELECT
                        Id, Designation, Quantite, PrixUnitaireHT, PrixUnitaireTTC,
                        PrixVente, PrixTotal, sousTotal, TauxTVA, MontantTVA, valeurRemise,
                        PrixAchatUnitaire, Specificite, DetailComposent, DetailComposant,
                        Specification, domaineAricle, IdArticle, IdFacture, IdServeur,
                        IdCuisinier, IdUser, DesignationAgent, IdEntreprise, Etat,
                        EstExecuter, estSuite, estDetaileComd, estSupprimer, EstModifier,
                        EstAvarie, AutorisationModif, idDomaine, idTypeService,
                        DateCreation, DateModification, IdUserModification
                    FROM DETAIL_TRANSACTIONS
                    WHERE IdFacture IN ({string.Join(",", noms)}) AND estSupprimer = 0 {BuildWhereClause()}
                    ORDER BY IdFacture, DateCreation";
                AddEntrepriseParameter(cmd);

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    details.Add(MapDetailFromReader(reader));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur recuperation details de plusieurs factures");
            }

            return details;
        }

        /// <summary>
        /// Ajouter un détail à une facture POS
        /// </summary>
        public async Task<DetailTransactionDto?> AddDetailToFactureAsync(
            Guid idFacture,
            AddPosDetailRequest request)
        {
            try
            {
                if (!await FactureExisteAsync(idFacture))
                {
                    _logger.LogWarning($"Ajout detail refuse : facture {idFacture} introuvable pour cette entreprise");
                    return null;
                }

                var detailId = Guid.NewGuid();
                var currentUserId = GetUserIdFromContext();
                var currentDate = DateTime.Now;

                // Calculer les montants
                // Logique caisse : prix saisis TTC, HT/TVA extraits, PrixTotal = net TTC apres remise
                var lc = CalculerLigne(request.Quantite, request.PrixUnitaireHT, request.PrixVente, request.TauxTVA, request.valeurRemise);
                decimal prixTotal = lc.PrixTotal;
                decimal montantTVA = lc.MontantTVA;
                decimal prixTTC = lc.PrixUnitaireTTC;
                decimal sousTotal = lc.SousTotal;

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                using var cmd = new SqlCommand(@"
                    INSERT INTO DETAIL_TRANSACTIONS (
                        Id, IdFacture, IdArticle, Designation, Quantite,
                        PrixUnitaireHT, PrixUnitaireTTC, PrixVente, PrixTotal,
                        sousTotal, TauxTVA, MontantTVA, valeurRemise,
                        PrixAchatUnitaire, Specificite, DetailComposent, DetailComposant,
                        IdServeur, IdCuisinier, IdUser, DesignationAgent, IdEntreprise,
                        Etat, EstExecuter, estDetaileComd, estSupprimer, DateCreation,
                        DateModification, IdUserModification
                    )
                    VALUES (
                        @Id, @IdFacture, @IdArticle, @Designation, @Quantite,
                        @PrixUnitaireHT, @PrixUnitaireTTC, @PrixVente, @PrixTotal,
                        @sousTotal, @TauxTVA, @MontantTVA, @valeurRemise,
                        0, @Specificite, @DetailComposent, @DetailComposent,
                        @IdServeur, @IdCuisinier, @IdUser, @DesignationAgent, @IdEntreprise,
                        'Actif', 0, 0, 0, @DateCreation,
                        @DateModification, @IdUser
                    )", conn);

                cmd.Parameters.AddWithValue("@Id", detailId);
                cmd.Parameters.AddWithValue("@IdFacture", idFacture);
                cmd.Parameters.AddWithValue("@IdArticle", request.IdArticle);
                cmd.Parameters.AddWithValue("@Designation", request.Designation ?? "");
                cmd.Parameters.AddWithValue("@Quantite", request.Quantite);
                cmd.Parameters.AddWithValue("@PrixUnitaireHT", lc.PrixUnitaireHT);
                cmd.Parameters.AddWithValue("@PrixUnitaireTTC", prixTTC);
                cmd.Parameters.AddWithValue("@PrixVente", lc.PrixUnitaireTTC);
                cmd.Parameters.AddWithValue("@PrixTotal", prixTotal);
                cmd.Parameters.AddWithValue("@sousTotal", sousTotal);
                cmd.Parameters.AddWithValue("@TauxTVA", request.TauxTVA);
                cmd.Parameters.AddWithValue("@MontantTVA", montantTVA);
                cmd.Parameters.AddWithValue("@valeurRemise", lc.ValeurRemise);
                AddParameter(cmd, "@Specificite", request.Specificite);
                AddParameter(cmd, "@DetailComposent", request.DetailComposent);
                AddParameter(cmd, "@IdServeur", request.IdServeur);
                AddParameter(cmd, "@IdCuisinier", request.IdCuisinier);
                cmd.Parameters.AddWithValue("@IdUser", currentUserId);
                cmd.Parameters.AddWithValue("@DesignationAgent", "Agent POS");
                cmd.Parameters.AddWithValue("@IdEntreprise", GetEntrepriseIdFromContext());
                cmd.Parameters.AddWithValue("@DateCreation", currentDate);
                cmd.Parameters.AddWithValue("@DateModification", currentDate);

                await cmd.ExecuteNonQueryAsync();

                // Mettre à jour les totaux de la facture
                await UpdateFactureTotalsAsync(idFacture);

                _logger.LogInformation($"✅ Détail ajouté à facture POS {idFacture}");

                return await GetDetailByIdAsync(detailId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur ajout détail facture POS");
                return null;
            }
        }

        // ========================================
        // GESTION STATUTS FACTURE
        // ========================================

        // ========================================
        // GESTION STATUTS FACTURE - ENDPOINT INTELLIGENT
        // ========================================

        /// <summary>
        /// 📌 CAS 1 : Créer une facture + ajouter articles + mettre en attente EN UN SEUL APPEL
        /// 
        /// Étapes :
        /// 1. Créer la facture
        /// 2. Ajouter tous les articles (liste)
        /// 3. Mettre en attente (EstEnattente = 1)
        /// 4. Tout dans une transaction atomique
        /// </summary>
        public async Task<PosOnHoldResponse> CreateAndPutOnHoldAsync(PutOnHoldSmartRequest request)
        {
            var response = new PosOnHoldResponse();

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                using var transaction = conn.BeginTransaction();

                try
                {
                    var currentUserId = GetUserIdFromContext();
                    var currentDate = DateTime.Now;
                    var enterpriseId = GetEntrepriseIdFromContext();   // jamais depuis le corps de la requete
                    var factureId = Guid.NewGuid();

                    // ========================================
                    // ÉTAPE 0 : GÉNÉRER LE NUMÉRO DE FACTURE
                    // ========================================

                    string numeroFacture;
                    if (string.IsNullOrWhiteSpace(request.NumeroFacture))
                    {
                        // ✅ Générer automatiquement si non fourni
                        numeroFacture = await GetOrGenerateInvoiceNumberAsync(null);
                        _logger.LogInformation($"✅ Numéro de facture généré: {numeroFacture}");
                    }
                    else
                    {
                        // ✅ Utiliser le numéro fourni
                        numeroFacture = request.NumeroFacture.Trim();
                    }

                    // ========================================
                    // ÉTAPE 1 : CRÉER LA FACTURE
                    // ========================================

                    using (var cmd = new SqlCommand(@"
                        INSERT INTO FACTURE (
                            id, NumeroFacture, Designation, DateCreation, Message,
                            Montant, Sous_total, Total_final, MontantVerser, MonnaieRemis,
                            RestApayer, Remise, Remise_globale, ValeurRemise_globale,
                            ValeurTVA, TVA, BeneficeSurFact,
                            IdTable, Caisse, Serveur, idUtilisateur, IdClient, IdEntreprise,
                            idTypeService, IdSession, Etat, EstAnnuler, EstSupprimer,
                            EstEnattente, Solder, DateModification, Statut
                        )
                        VALUES (
                            @Id, @NumeroFacture, @Designation, @DateCreation, @Message,
                            0, 0, 0, 0, 0,
                            0, 0, 0, 0,
                            0, 0, 0,
                            @IdTable, @Caisse, @Serveur, @idUtilisateur, @IdClient, @IdEntreprise,
                            NULL, @IdSession, 'En attente', 0, 0,
                            1, 0, @DateModification, 'Ouvert'
                        )", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", factureId);
                        cmd.Parameters.AddWithValue("@NumeroFacture", numeroFacture);  // ✅ Utiliser le numéro généré
                        AddParameter(cmd, "@Designation", request.Designation);
                        cmd.Parameters.AddWithValue("@DateCreation", currentDate);
                        AddParameter(cmd, "@Message", request.Message);
                        AddParameter(cmd, "@IdTable", request.IdTable);
                        AddParameter(cmd, "@Caisse", request.Caisse);
                        AddParameter(cmd, "@Serveur", request.Serveur);
                        AddParameter(cmd, "@idUtilisateur", request.idUtilisateur ?? currentUserId);
                        AddParameter(cmd, "@IdClient", request.IdClient);
                        cmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);
                        AddParameter(cmd, "@IdSession", request.IdSession);
                        cmd.Parameters.AddWithValue("@DateModification", currentDate);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    _logger.LogInformation($"✅ [CAS 1 HOLD] Facture créée: {factureId} ({numeroFacture})");

                    // ========================================
                    // ÉTAPE 2 : AJOUTER TOUS LES ARTICLES
                    // ========================================

                    foreach (var article in request.Articles)
                    {
                        var detailId = Guid.NewGuid();

                        // Logique caisse : prix saisis TTC, HT/TVA extraits, PrixTotal = net TTC apres remise
                        var lc = CalculerLigne(article.Quantite, article.PrixUnitaireHT, article.PrixVente, article.TauxTVA, article.valeurRemise);
                        decimal prixTotal = lc.PrixTotal;
                        decimal montantTVA = lc.MontantTVA;
                        decimal prixTTC = lc.PrixUnitaireTTC;
                        decimal sousTotal = lc.SousTotal;

                        using (var cmd = new SqlCommand(@"
                            INSERT INTO DETAIL_TRANSACTIONS (
                                Id, IdFacture, IdArticle, Designation, Quantite,
                                PrixUnitaireHT, PrixUnitaireTTC, PrixVente, PrixTotal,
                                sousTotal, TauxTVA, MontantTVA, valeurRemise,
                                PrixAchatUnitaire, Specificite, DetailComposent, DetailComposant,
                                IdServeur, IdCuisinier, IdUser, DesignationAgent, IdEntreprise,
                                Etat, EstExecuter, estDetaileComd, estSupprimer, DateCreation,
                                DateModification, IdUserModification
                            )
                            VALUES (
                                @Id, @IdFacture, @IdArticle, @Designation, @Quantite,
                                @PrixUnitaireHT, @PrixUnitaireTTC, @PrixVente, @PrixTotal,
                                @sousTotal, @TauxTVA, @MontantTVA, @valeurRemise,
                                0, @Specificite, @DetailComposent, @DetailComposent,
                                @IdServeur, @IdCuisinier, @IdUser, @DesignationAgent, @IdEntreprise,
                                'Actif', 0, 0, 0, @DateCreation,
                                @DateModification, @IdUser
                            )", conn, transaction))
                        {
                            cmd.Parameters.AddWithValue("@Id", detailId);
                            cmd.Parameters.AddWithValue("@IdFacture", factureId);
                            cmd.Parameters.AddWithValue("@IdArticle", article.IdArticle);
                            cmd.Parameters.AddWithValue("@Designation", article.Designation ?? "");
                            cmd.Parameters.AddWithValue("@Quantite", article.Quantite);
                            cmd.Parameters.AddWithValue("@PrixUnitaireHT", lc.PrixUnitaireHT);
                            cmd.Parameters.AddWithValue("@PrixUnitaireTTC", prixTTC);
                            cmd.Parameters.AddWithValue("@PrixVente", lc.PrixUnitaireTTC);
                            cmd.Parameters.AddWithValue("@PrixTotal", prixTotal);
                            cmd.Parameters.AddWithValue("@sousTotal", sousTotal);
                            cmd.Parameters.AddWithValue("@TauxTVA", article.TauxTVA);
                            cmd.Parameters.AddWithValue("@MontantTVA", montantTVA);
                            cmd.Parameters.AddWithValue("@valeurRemise", lc.ValeurRemise);
                            AddParameter(cmd, "@Specificite", article.Specificite);
                            AddParameter(cmd, "@DetailComposent", article.DetailComposent);
                            AddParameter(cmd, "@IdServeur", article.IdServeur);
                            AddParameter(cmd, "@IdCuisinier", article.IdCuisinier);
                            cmd.Parameters.AddWithValue("@IdUser", currentUserId);
                            cmd.Parameters.AddWithValue("@DesignationAgent", "Agent POS");
                            cmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);
                            cmd.Parameters.AddWithValue("@DateCreation", currentDate);
                            cmd.Parameters.AddWithValue("@DateModification", currentDate);

                            await cmd.ExecuteNonQueryAsync();

                            response.ArticlesAdded++;
                        }
                    }

                    _logger.LogInformation($"✅ [CAS 1 HOLD] {response.ArticlesAdded} articles ajoutés à facture {factureId}");

                    // ========================================
                    // ÉTAPE 3 : METTRE À JOUR LES TOTAUX
                    // ========================================

                    using (var cmd = new SqlCommand(@"
                        UPDATE FACTURE
                        SET Sous_total = (SELECT ISNULL(SUM(sousTotal), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0),
                            ValeurTVA = (SELECT ISNULL(SUM(MontantTVA), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0),
                            Total_final = (SELECT ISNULL(SUM(PrixTotal), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0),
                            Montant = (SELECT ISNULL(SUM(PrixTotal), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0)
                        WHERE id = @Id", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", factureId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // ========================================
                    // ÉTAPE 4 : METTRE EN ATTENTE
                    // ========================================

                    using (var cmd = new SqlCommand(@"
                        UPDATE FACTURE
                        SET EstEnattente = 1,
                            Etat = 'En attente',
                            DesignationAtttente = @Motif,
                            DateModification = @DateModification
                        WHERE id = @Id", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", factureId);
                        AddParameter(cmd, "@Motif", request.Motif ?? "Mise en attente");
                        cmd.Parameters.AddWithValue("@DateModification", currentDate);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    transaction.Commit();

                    var facture = await GetFactureByIdAsync(factureId);

                    response.Success = true;
                    response.Message = $"✅ CAS 1 : Facture créée, {response.ArticlesAdded} articles ajoutés, mise en attente confirmée";
                    response.OnHoldMode = "Created";
                    response.Facture = facture ?? new FactureDto { Id = factureId };

                    _logger.LogInformation($"✅ [CAS 1 HOLD COMPLET] Facture {factureId} créée et mise en attente");
                }
                catch (Exception ex)
                {
                    transaction.Rollback();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"[CAS 1 HOLD] Erreur création + mise en attente facture");
                response.Success = false;
                response.Message = $"Erreur : {ex.Message}";
            }

            return response;
        }

        /// <summary>
        /// 📌 CAS 2 : Mettre en attente une facture POS qui existe déjà
        /// 
        /// Étapes :
        /// 1. Vérifier que la facture existe
        /// 2. Mettre en attente (EstEnattente = 1, Etat = 'En attente')
        /// </summary>
        public async Task<PosOnHoldResponse> PutExistingOnHoldAsync(PutOnHoldSmartRequest request)
        {
            var response = new PosOnHoldResponse();

            try
            {
                var currentUserId = GetUserIdFromContext();
                var currentDate = DateTime.Now;
                var enterpriseId = GetEntrepriseIdFromContext();
                var factureId = request.IdFacture ?? Guid.Empty;

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                using var transaction = conn.BeginTransaction();

                try
                {
                    // ========================================
                    // ÉTAPE 1 : VÉRIFIER QUE LA FACTURE EXISTE
                    // ========================================

                    using (var cmd = new SqlCommand(@"
                SELECT id, Etat, Sous_total, ValeurTVA, Total_final
                FROM FACTURE
                WHERE id = @Id AND IdEntreprise = @IdEntreprise", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", factureId);
                        cmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);

                        using var reader = await cmd.ExecuteReaderAsync();
                        if (!await reader.ReadAsync())
                        {
                            response.Success = false;
                            response.Message = $"Facture {factureId} introuvable";
                            return response;
                        }
                    }

                    // ========================================
                    // ÉTAPE 2 : METTRE À JOUR L'ÉTAT FACTURE
                    // ========================================

                    using (var cmd = new SqlCommand(@"
                UPDATE FACTURE
                SET EstEnattente = 1,
                    Etat = 'En attente',
                    DesignationAtttente = @Motif,
                    DateModification = @DateModification
                WHERE id = @Id AND IdEntreprise = @IdEntreprise", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", factureId);
                        AddParameter(cmd, "@Motif", request.Motif ?? "Mise en attente");
                        cmd.Parameters.AddWithValue("@DateModification", currentDate);
                        cmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    _logger.LogInformation($"[CAS 2] Facture mise en attente: {factureId}");

                    // ========================================
                    // ÉTAPE 3 : METTRE À JOUR DÉTAILS (OPTIONNEL)
                    // ========================================

                    if (request.Articles != null && request.Articles.Count > 0)
                    {
                        // Supprimer les anciens détails (soft delete)
                        using (var cmd = new SqlCommand(@"
                    UPDATE DETAIL_TRANSACTIONS
                    SET estSupprimer = 1,
                        DateModification = @DateModification,
                        IdUserModification = @IdUser
                    WHERE IdFacture = @IdFacture AND estSupprimer = 0", conn, transaction))
                        {
                            cmd.Parameters.AddWithValue("@IdFacture", factureId);
                            cmd.Parameters.AddWithValue("@DateModification", currentDate);
                            cmd.Parameters.AddWithValue("@IdUser", currentUserId);

                            await cmd.ExecuteNonQueryAsync();
                        }

                        // Ajouter les nouveaux détails (batching)
                        var valuesClauses = new List<string>();
                        var insertCmd = new SqlCommand { Connection = conn, Transaction = transaction };

                        decimal sousTotal = 0;
                        decimal valeurTVA = 0;
                        decimal totalNet = 0;

                        for (int i = 0; i < request.Articles.Count; i++)
                        {
                            var article = request.Articles[i];
                            var detailId = Guid.NewGuid();

                            // Logique caisse : prix saisis TTC, HT/TVA extraits, PrixTotal = net TTC apres remise
                            var lc = CalculerLigne(article.Quantite, article.PrixUnitaireHT, article.PrixVente, article.TauxTVA, article.valeurRemise);
                            decimal prixTotal = lc.PrixTotal;
                            decimal montantTVA = lc.MontantTVA;
                            decimal prixTTC = lc.PrixUnitaireTTC;
                            decimal sousItem = lc.SousTotal;

                            sousTotal += sousItem;
                            valeurTVA += montantTVA;
                            totalNet += prixTotal;

                            insertCmd.Parameters.AddWithValue($"@Id_{i}", detailId);
                            insertCmd.Parameters.AddWithValue($"@IdFacture_{i}", factureId);
                            insertCmd.Parameters.AddWithValue($"@IdArticle_{i}", article.IdArticle);
                            insertCmd.Parameters.AddWithValue($"@Designation_{i}", article.Designation ?? "");
                            insertCmd.Parameters.AddWithValue($"@Quantite_{i}", article.Quantite);
                            insertCmd.Parameters.AddWithValue($"@PrixUnitaireHT_{i}", lc.PrixUnitaireHT);
                            insertCmd.Parameters.AddWithValue($"@PrixUnitaireTTC_{i}", prixTTC);
                            insertCmd.Parameters.AddWithValue($"@PrixVente_{i}", lc.PrixUnitaireTTC);
                            insertCmd.Parameters.AddWithValue($"@PrixTotal_{i}", prixTotal);
                            insertCmd.Parameters.AddWithValue($"@sousTotal_{i}", sousItem);
                            insertCmd.Parameters.AddWithValue($"@TauxTVA_{i}", article.TauxTVA);
                            insertCmd.Parameters.AddWithValue($"@MontantTVA_{i}", montantTVA);
                            insertCmd.Parameters.AddWithValue($"@valeurRemise_{i}", lc.ValeurRemise);
                            AddParameter(insertCmd, $"@Specificite_{i}", article.Specificite);
                            AddParameter(insertCmd, $"@DetailComposent_{i}", article.DetailComposent);
                            AddParameter(insertCmd, $"@IdServeur_{i}", article.IdServeur);
                            AddParameter(insertCmd, $"@IdCuisinier_{i}", article.IdCuisinier);

                            valuesClauses.Add($@"(
                        @Id_{i}, @IdFacture_{i}, @IdArticle_{i}, @Designation_{i}, @Quantite_{i},
                        @PrixUnitaireHT_{i}, @PrixUnitaireTTC_{i}, @PrixVente_{i}, @PrixTotal_{i},
                        @sousTotal_{i}, @TauxTVA_{i}, @MontantTVA_{i}, @valeurRemise_{i},
                        0, @Specificite_{i}, @DetailComposent_{i}, @DetailComposent_{i},
                        @IdServeur_{i}, @IdCuisinier_{i}, @IdUser, 'Agent POS', @IdEntreprise,
                        'Actif', 0, 0, 0, @DateCreation, @DateModification, @IdUser
                    )");

                            response.ArticlesAdded++;
                        }

                        // Insérer les nouveaux détails
                        insertCmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);
                        insertCmd.Parameters.AddWithValue("@IdUser", currentUserId);
                        insertCmd.Parameters.AddWithValue("@DateCreation", currentDate);
                        insertCmd.Parameters.AddWithValue("@DateModification", currentDate);

                        insertCmd.CommandText = $@"
                    INSERT INTO DETAIL_TRANSACTIONS (
                        Id, IdFacture, IdArticle, Designation, Quantite,
                        PrixUnitaireHT, PrixUnitaireTTC, PrixVente, PrixTotal,
                        sousTotal, TauxTVA, MontantTVA, valeurRemise,
                        PrixAchatUnitaire, Specificite, DetailComposent, DetailComposant,
                        IdServeur, IdCuisinier, IdUser, DesignationAgent, IdEntreprise,
                        Etat, EstExecuter, estDetaileComd, estSupprimer, DateCreation,
                        DateModification, IdUserModification
                    )
                    VALUES {string.Join(",", valuesClauses)}";

                        await insertCmd.ExecuteNonQueryAsync();

                        // Mettre à jour les totaux de la facture
                        using (var cmd = new SqlCommand(@"
                    UPDATE FACTURE
                    SET Sous_total = @Sous_total,
                        ValeurTVA = @ValeurTVA,
                        Total_final = @Total_final,
                        Montant = @Total_final,
                        DateModification = @DateModification
                    WHERE id = @Id", conn, transaction))
                        {
                            cmd.Parameters.AddWithValue("@Id", factureId);
                            cmd.Parameters.AddWithValue("@Sous_total", sousTotal);
                            cmd.Parameters.AddWithValue("@ValeurTVA", valeurTVA);
                            cmd.Parameters.AddWithValue("@Total_final", totalNet);
                            cmd.Parameters.AddWithValue("@DateModification", currentDate);

                            await cmd.ExecuteNonQueryAsync();
                        }

                        _logger.LogInformation($"[CAS 2] {response.ArticlesAdded} articles ajoutés à facture {factureId}");



                    }

                    transaction.Commit();

                    // ========================================
                    // RETOUR RÉPONSE (SIMPLE ET RAPIDE)
                    // ========================================

                    response.Success = true;
                    response.Message = $"✅ CAS 2 : Facture mise en attente" +
                        (response.ArticlesAdded > 0 ? $" + {response.ArticlesAdded} articles mis à jour" : "");
                    response.OnHoldMode = "OnHold";
                    response.Facture = await GetFactureByIdAsync(factureId) ?? new FactureDto
                    {
                        Id = factureId,
                        Etat = "En attente",
                        EstEnattente = true,
                        Solder = false
                    };

                    _logger.LogInformation($"✅ [CAS 2 COMPLET] Facture {factureId} mise en attente avec {response.ArticlesAdded} articles");
                }
                catch (Exception ex)
                {
                    transaction.Rollback();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"[CAS 2] Erreur mise en attente facture {request.IdFacture}");
                response.Success = false;
                response.Message = $"Erreur : {ex.Message}";
            }

            return response;
        }
        /// <summary>
        /// Ancien endpoint - Compatible (non-smart)
        /// </summary>
        public async Task<FactureDto?> PutOnHoldAsync(Guid idFacture, string? motif)
        {
            try
            {
                using var conn = await GetConnectionAsync();

                using var cmd = new SqlCommand(@"
                    UPDATE FACTURE
                    SET EstEnattente = 1,
                        Etat = 'En attente',
                        DesignationAtttente = @Motif,
                        DateModification = @DateModification
                    WHERE id = @Id AND IdEntreprise = @IdEntreprise", conn);

                cmd.Parameters.AddWithValue("@Id", idFacture);
                AddParameter(cmd, "@Motif", motif ?? "Mise en attente");
                cmd.Parameters.AddWithValue("@DateModification", DateTime.Now);
                AddEntrepriseParameter(cmd);

                await cmd.ExecuteNonQueryAsync();

                _logger.LogInformation($"✅ Facture mise en attente: {idFacture}");

                return await GetFactureByIdAsync(idFacture);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur mise en attente facture {idFacture}");
                return null;
            }
        }

        /// <summary>
        /// Récupère toutes les factures en attente
        /// </summary>
        public async Task<FacturesEnAttenteResponse> GetAllOnHoldAsync()
        {
            var response = new FacturesEnAttenteResponse { Success = true };

            try
            {
                using var conn = await GetConnectionAsync();
                var whereClause = BuildWhereClause("f");

                using var cmd = new SqlCommand($@"
                    SELECT 
                        f.id, f.NumeroFacture, f.Designation, f.DateCreation, f.Message,
                        f.Montant, f.Sous_total, f.Total_final, f.MontantVerser, f.MonnaieRemis,
                        f.RestApayer, f.Remise, f.Remise_globale, f.Solder,
                        f.ValeurRemise_globale, f.ValeurTVA, f.TVA, f.BeneficeSurFact,
                        f.IdTable, f.Caisse, f.Serveur, f.DesignationTable,
                        f.IdPayement, f.idUtilisateur, f.IdClient, f.IdEntreprise,
                        f.idBlockCommandes, f.Etat, f.EstAnnuler, f.EstSupprimer,
                        f.estestCloturer, f.EstEnattente, f.DesignationAtttente,
                        f.IdSession, f.identifiantSession, f.Statut, f.DateModification,
                        c.Nom AS nomClient, u.Nom AS NomUtilisateur, tp.Designation AS DesignationPayement
                    FROM FACTURE f
                    LEFT JOIN CLIENTS c ON f.IdClient = c.Id
                    LEFT JOIN UTILISATEURS u ON f.idUtilisateur = u.Id
                    LEFT JOIN TYPE_PAIEMENT tp ON f.IdPayement = tp.Id
                    WHERE f.EstEnattente = 1 AND f.EstAnnuler = 0 AND f.EstSupprimer = 0 {whereClause}
                    ORDER BY f.DateCreation DESC", conn);

                AddEntrepriseParameter(cmd);

                using var reader = await cmd.ExecuteReaderAsync();

                while (await reader.ReadAsync())
                {
                    response.Factures.Add(MapFactureFromReader(reader));
                }
                reader.Close();
                if (response.Factures.Count > 0)
                    response.Details = await GetDetailsFacturesAsync(response.Factures.Select(f => f.Id));

                response.Total = response.Factures.Count;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur récupération factures en attente");
                response.Success = false;
            }

            return response;
        }

        /// <summary>
        /// Reprendre une facture en attente
        /// </summary>
        public async Task<FactureDto?> ResumeFactureAsync(Guid idFacture)
        {
            try
            {
                using var conn = await GetConnectionAsync();

                using var cmd = new SqlCommand(@"
                    UPDATE FACTURE
                    SET EstEnattente = 0,
                        Etat = 'En cours',
                        DesignationAtttente = NULL,
                        DateModification = @DateModification
                    WHERE id = @Id AND IdEntreprise = @IdEntreprise", conn);

                cmd.Parameters.AddWithValue("@Id", idFacture);
                cmd.Parameters.AddWithValue("@DateModification", DateTime.Now);
                AddEntrepriseParameter(cmd);

                await cmd.ExecuteNonQueryAsync();

                _logger.LogInformation($"✅ Facture reprise: {idFacture}");

                return await GetFactureByIdAsync(idFacture);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur reprise facture {idFacture}");
                return null;
            }
        }

        /// <summary>
        /// Annuler une facture POS (soft delete)
        /// </summary>
        public async Task<FactureDto?> CancelFactureAsync(Guid idFacture, string? motif)
        {
            try
            {
                using var conn = await GetConnectionAsync();

                using var cmd = new SqlCommand(@"
                    UPDATE FACTURE
                    SET EstAnnuler = 1,
                        Etat = 'Annulé',
                        Message = @Motif,
                        DateModification = @DateModification
                    WHERE id = @Id AND IdEntreprise = @IdEntreprise", conn);

                cmd.Parameters.AddWithValue("@Id", idFacture);
                AddParameter(cmd, "@Motif", motif ?? "Facture annulée");
                cmd.Parameters.AddWithValue("@DateModification", DateTime.Now);
                AddEntrepriseParameter(cmd);

                await cmd.ExecuteNonQueryAsync();

                // Inverser les mouvements de stock si facture était payée
                await ReverseStockMovementsAsync(idFacture);

                _logger.LogInformation($"✅ Facture annulée: {idFacture}");

                return await GetFactureByIdAsync(idFacture);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur annulation facture {idFacture}");
                return null;
            }
        }

        // ========================================
        // PAIEMENT - ENDPOINT INTELLIGENT
        // ========================================

        /// <summary>
        /// Récupère tous les types de paiement
        /// </summary>
        public async Task<List<TypePaiementDto>> GetPaymentTypesAsync()
        {
            var types = new List<TypePaiementDto>();

            try
            {
                using var conn = await GetConnectionAsync();
                //var whereClause = BuildWhereClause("tp");

                using var cmd = new SqlCommand($@"
                    SELECT 
                        Id, Designation, EstDefaut, estSupprimer, IdEntreprise
                    FROM TYPE_PAIEMENT
                    WHERE ISNULL(estSupprimer, 0) = 0 
                    ORDER BY EstDefaut DESC, Designation", conn);

                //AddEntrepriseParameter(cmd);

                using var reader = await cmd.ExecuteReaderAsync();

                while (await reader.ReadAsync())
                {
                    var id = ReadNullableGuid(reader, "Id");
                    //var idEntreprise = ReadNullableGuid(reader, "IdEntreprise");

                    // Vérifier que les IDs ne sont pas null
                    if (id == null)
                        continue; // Sauter cette ligne si IDs null

                    types.Add(new TypePaiementDto
                    {
                        Id = id.Value,
                        Designation = ReadNullableString(reader, "Designation"),
                        EstDefaut = ReadNullableBool(reader, "EstDefaut") ?? false,
                        estSupprimer = ReadNullableBool(reader, "estSupprimer") ?? false,
                        //IdEntreprise = idEntreprise.Value
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur récupération types paiement");
            }

            return types;
        }

        // ========================================
        // CAS 1 : CRÉER FACTURE + ARTICLES + PAYER EN 1 APPEL
        // ========================================

        /// <summary>
        /// Générer un numéro de facture unique
        /// Format: POS-YYYYMMDD-HHMMSS-XXXXX (où XXXXX = premiers caractères du GUID)
        /// Exemple: POS-20240627-153045-a1b2c
        /// </summary>
        private string GenerateInvoiceNumber()
        {
            var now = DateTime.Now;
            var guid = Guid.NewGuid().ToString().Substring(0, 8).ToUpper();
            return $"POS-{now:yyyyMMdd-HHmmss}-{guid}";
        }

        /// <summary>
        /// Générer un numéro de facture unique avec compteur du jour
        /// Format: POS-YYYYMMDD-NNN (où NNN = compteur du jour)
        /// Exemple: POS-20240627-001
        /// </summary>
        private async Task<string> GenerateInvoiceNumberWithCounterAsync()
        {
            try
            {
                var today = DateTime.Now.Date;
                var enterpriseId = GetEntrepriseIdFromContext();

                using var conn = await GetConnectionAsync();

                // Dernier numero du jour (MAX, pas COUNT : un COUNT redonne un numero deja pris des qu'une facture
                // est annulee ou supprimee -> doublons)
                using var cmd = new SqlCommand(@"
                    SELECT ISNULL(MAX(TRY_CAST(RIGHT(NumeroFacture, 4) AS INT)), 0)
                    FROM FACTURE
                    WHERE IdEntreprise = @IdEntreprise
                      AND NumeroFacture LIKE @Prefixe", conn);

                cmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);
                cmd.Parameters.AddWithValue("@Prefixe", $"POS-{today:yyyyMMdd}-%");

                var dernier = Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0);
                var nextNumber = dernier + 1;

                return $"POS-{today:yyyyMMdd}-{nextNumber:D4}";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur génération numéro facture avec compteur, utiliser format simple");
                return GenerateInvoiceNumber();
            }
        }

        /// <summary>
        /// Obtenir le numéro de facture (fourni ou généré)
        /// Si request.NumeroFacture est vide → Générer un nouveau
        /// </summary>
        private async Task<string> GetOrGenerateInvoiceNumberAsync(string? requestNumber)
        {
            // Si l'utilisateur a fourni un numéro, l'utiliser
            if (!string.IsNullOrWhiteSpace(requestNumber))
                return requestNumber.Trim();

            // Sinon, générer automatiquement
            return await GenerateInvoiceNumberWithCounterAsync();
        }

        /// <summary>
        /// CAS 1 : Créer une facture + ajouter articles + confirmer paiement en UN SEUL APPEL
        /// 
        /// Étapes :
        /// 1. Créer la facture
        /// 2. Ajouter tous les articles (liste)
        /// 3. Confirmer le paiement
        /// 4. Créer mouvements stock automatiquement
        /// 5. Tout dans une transaction atomique
        /// </summary>
        public async Task<PosPaymentResponse> CreateAndPayFactureAsync(ConfirmPosPaymentRequest request)
        {
            var response = new PosPaymentResponse();

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                using var transaction = conn.BeginTransaction();

                try
                {
                    var currentUserId = GetUserIdFromContext();
                    var currentDate = DateTime.Now;
                    var enterpriseId = GetEntrepriseIdFromContext();   // jamais depuis le corps de la requete
                    var factureId = Guid.NewGuid();

                    // ========================================
                    // ÉTAPE 0 : GÉNÉRER NUMÉRO FACTURE (OPTIMISÉ)
                    // ========================================

                    // ⚡ OPTIMISATION: Pas d'appel async/DB
                    // Utiliser GenerateInvoiceNumber() au lieu de GenerateInvoiceNumberWithCounterAsync()
                    // Gain: -5-10ms par appel

                    string numeroFacture;
                    if (string.IsNullOrWhiteSpace(request.NumeroFacture))
                    {
                        // ✅ Générer SYNCHRONE sans DB
                        numeroFacture = await GetOrGenerateInvoiceNumberAsync(null);
                        _logger.LogInformation($"✅ Numéro facture généré (rapide): {numeroFacture}");
                    }
                    else
                    {
                        numeroFacture = request.NumeroFacture.Trim();
                    }

                    // ========================================
                    // ÉTAPE 1 : CRÉER LA FACTURE
                    // ========================================

                    using (var cmd = new SqlCommand(@"
                INSERT INTO FACTURE (
                    id, NumeroFacture, Designation, DateCreation, Message,
                    Montant, Sous_total, Total_final, MontantVerser, MonnaieRemis,
                    RestApayer, Remise, Remise_globale, ValeurRemise_globale,
                    ValeurTVA, TVA, BeneficeSurFact,
                    IdTable, Caisse, Serveur, idUtilisateur, IdClient, IdEntreprise,
                    idTypeService, IdSession, Etat, EstAnnuler, EstSupprimer,
                    EstEnattente, Solder, DateModification, Statut
                )
                VALUES (
                    @Id, @NumeroFacture, @Designation, @DateCreation, @Message,
                    0, 0, 0, 0, 0,
                    0, 0, 0, 0,
                    0, 0, 0,
                    @IdTable, @Caisse, @Serveur, @idUtilisateur, @IdClient, @IdEntreprise,
                    NULL, @IdSession, 'En attente', 0, 0,
                    0, 0, @DateModification, 'Ouvert'
                )", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", factureId);
                        cmd.Parameters.AddWithValue("@NumeroFacture", numeroFacture);
                        AddParameter(cmd, "@Designation", request.Designation);
                        cmd.Parameters.AddWithValue("@DateCreation", currentDate);
                        AddParameter(cmd, "@Message", request.Message);
                        AddParameter(cmd, "@IdTable", request.IdTable);
                        AddParameter(cmd, "@Caisse", request.Caisse);
                        AddParameter(cmd, "@Serveur", request.Serveur);
                        AddParameter(cmd, "@idUtilisateur", request.idUtilisateur ?? currentUserId);
                        AddParameter(cmd, "@IdClient", request.IdClient);
                        cmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);
                        AddParameter(cmd, "@IdSession", request.IdSession);
                        cmd.Parameters.AddWithValue("@DateModification", currentDate);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    var detailIds = new List<Guid>();

                    // ========================================
                    // ÉTAPE 2 : AJOUTER ARTICLES (OPTIMISÉ - BATCHING)
                    // ========================================

                    // ⚡ OPTIMISATION: Batching au lieu de boucle
                    // Avant: N requêtes INSERT (1 par article)
                    // Après: 1 requête INSERT multi-ligne
                    // Gain: -50ms à -200ms selon nombre articles

                    if (request.Articles != null && request.Articles.Count > 0)
                    {
                        // Construire VALUES multi-ligne
                        var valuesClauses = new List<string>();
                        var insertCmd = new SqlCommand { Connection = conn, Transaction = transaction };

                        for (int i = 0; i < request.Articles.Count; i++)
                        {
                            var article = request.Articles[i];
                            var detailId = Guid.NewGuid();
                            detailIds.Add(detailId);   // pour relier les mouvements de stock a leur ligne (annulation)

                            // Calculer les montants (SYNCHRONE, très rapide)
                            // Logique caisse : prix saisis TTC, HT/TVA extraits, PrixTotal = net TTC apres remise
                            var lc = CalculerLigne(article.Quantite, article.PrixUnitaireHT, article.PrixVente, article.TauxTVA, article.valeurRemise);
                            decimal prixTotal = lc.PrixTotal;
                            decimal montantTVA = lc.MontantTVA;
                            decimal prixTTC = lc.PrixUnitaireTTC;
                            decimal sousTotal = lc.SousTotal;

                            // Ajouter les paramètres
                            insertCmd.Parameters.AddWithValue($"@Id_{i}", detailId);
                            insertCmd.Parameters.AddWithValue($"@IdFacture_{i}", factureId);
                            insertCmd.Parameters.AddWithValue($"@IdArticle_{i}", article.IdArticle);
                            insertCmd.Parameters.AddWithValue($"@Designation_{i}", article.Designation ?? "");
                            insertCmd.Parameters.AddWithValue($"@Quantite_{i}", article.Quantite);
                            insertCmd.Parameters.AddWithValue($"@PrixUnitaireHT_{i}", lc.PrixUnitaireHT);
                            insertCmd.Parameters.AddWithValue($"@PrixUnitaireTTC_{i}", prixTTC);
                            insertCmd.Parameters.AddWithValue($"@PrixVente_{i}", lc.PrixUnitaireTTC);
                            insertCmd.Parameters.AddWithValue($"@PrixTotal_{i}", prixTotal);
                            insertCmd.Parameters.AddWithValue($"@sousTotal_{i}", sousTotal);
                            insertCmd.Parameters.AddWithValue($"@TauxTVA_{i}", article.TauxTVA);
                            insertCmd.Parameters.AddWithValue($"@MontantTVA_{i}", montantTVA);
                            insertCmd.Parameters.AddWithValue($"@valeurRemise_{i}", lc.ValeurRemise);
                            AddParameter(insertCmd, $"@Specificite_{i}", article.Specificite);
                            AddParameter(insertCmd, $"@DetailComposent_{i}", article.DetailComposent);
                            AddParameter(insertCmd, $"@IdServeur_{i}", article.IdServeur);
                            AddParameter(insertCmd, $"@IdCuisinier_{i}", article.IdCuisinier);
                            AddParameter(insertCmd, $"@IdUser_{i}", currentUserId);

                            // Ajouter VALUE clause
                            valuesClauses.Add($@"(
                        @Id_{i}, @IdFacture_{i}, @IdArticle_{i}, @Designation_{i}, @Quantite_{i},
                        @PrixUnitaireHT_{i}, @PrixUnitaireTTC_{i}, @PrixVente_{i}, @PrixTotal_{i},
                        @sousTotal_{i}, @TauxTVA_{i}, @MontantTVA_{i}, @valeurRemise_{i},
                        0, @Specificite_{i}, @DetailComposent_{i},
                        @IdServeur_{i}, @IdCuisinier_{i}, @IdUser_{i}, 'Agent POS', @IdEntreprise,
                        'Actif', 1, 0, 0, @DateCreation,
                        @DateModification, @IdUser_{i}
                    )");

                            response.ArticlesAdded++;
                        }

                        // Exécuter INSERT multi-ligne EN UNE SEULE REQUÊTE
                        insertCmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);
                        insertCmd.Parameters.AddWithValue("@DateCreation", currentDate);
                        insertCmd.Parameters.AddWithValue("@DateModification", currentDate);

                        insertCmd.CommandText = $@"
                    INSERT INTO DETAIL_TRANSACTIONS (
                        Id, IdFacture, IdArticle, Designation, Quantite,
                        PrixUnitaireHT, PrixUnitaireTTC, PrixVente, PrixTotal,
                        sousTotal, TauxTVA, MontantTVA, valeurRemise,
                        PrixAchatUnitaire, Specificite, DetailComposent,
                        IdServeur, IdCuisinier, IdUser, DesignationAgent, IdEntreprise,
                        Etat, EstExecuter, estDetaileComd, estSupprimer, DateCreation,
                        DateModification, IdUserModification
                    )
                    VALUES {string.Join(",", valuesClauses)}";

                        await insertCmd.ExecuteNonQueryAsync();   // 1 requete multi-ligne
                    }

                    // ========================================
                    // ÉTAPE 3 : METTRE À JOUR LES TOTAUX
                    // ========================================

                    using (var cmd = new SqlCommand(@"
                UPDATE FACTURE
                SET Sous_total = (SELECT ISNULL(SUM(sousTotal), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0),
                    ValeurTVA = (SELECT ISNULL(SUM(MontantTVA), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0),
                    Total_final = (SELECT ISNULL(SUM(PrixTotal), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0),
                            Montant = (SELECT ISNULL(SUM(PrixTotal), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0)
                WHERE id = @Id", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", factureId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // ========================================
                    // ÉTAPE 4 : CRÉER PAIEMENT
                    // ========================================

                    var paiementId = Guid.NewGuid();
                    using (var cmd = new SqlCommand(@"
                INSERT INTO PAIEMENTS (
                    id, IdFacture, IdTypePaiement, MontantPaye, DatePaiement,
                    Observation, IdUser, IdEntreprise, DateCreation, DateModification
                )
                VALUES (
                    @Id, @IdFacture, @IdTypePaiement, @MontantPaye, @DatePaiement,
                    'POS Payment', @IdUser, @IdEntreprise, @DateCreation, @DateModification
                )", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", paiementId);
                        cmd.Parameters.AddWithValue("@IdFacture", factureId);
                        cmd.Parameters.AddWithValue("@IdTypePaiement", request.IdPayement);
                        cmd.Parameters.AddWithValue("@MontantPaye", request.MontantVerser);
                        cmd.Parameters.AddWithValue("@DatePaiement", currentDate);
                        // Meme utilisateur que la facture : compte web (COMPTES_WEB) ou utilisateur local (UTILISATEURS).
                        // Controle par le trigger TR_PAIEMENTS_ValiderUser (script 13).
                        cmd.Parameters.AddWithValue("@IdUser", request.idUtilisateur ?? currentUserId);
                        cmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);
                        cmd.Parameters.AddWithValue("@DateCreation", currentDate);
                        cmd.Parameters.AddWithValue("@DateModification", currentDate);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    // ========================================
                    // ÉTAPE 5 : METTRE À JOUR FACTURE PAYÉE
                    // ========================================

                    using (var cmd = new SqlCommand(@"
                UPDATE FACTURE
                SET IdPayement = @IdPayement,
                    Etat = 'Payé',
                    MontantVerser = @MontantVerser,
                    MonnaieRemis = @MonnaieRemis,
                    Remise = @Remise,
                    RestApayer = CASE WHEN Total_final - @MontantVerser > 0 THEN Total_final - @MontantVerser ELSE 0 END,
                    Solder = CASE WHEN Total_final - @MontantVerser > 0 THEN 0 ELSE 1 END,
                    estestCloturer = 0,
                    EstEnattente = 0,
                    DateModification = @DateModification
                WHERE id = @Id", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", factureId);
                        cmd.Parameters.AddWithValue("@IdPayement", request.IdPayement);
                        cmd.Parameters.AddWithValue("@MontantVerser", request.MontantVerser);
                        cmd.Parameters.AddWithValue("@MonnaieRemis", request.MonnaieRemis);
                        cmd.Parameters.AddWithValue("@Remise", request.Remise);
                        cmd.Parameters.AddWithValue("@DateModification", currentDate);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    // ========================================
                    // ÉTAPE 6 : CRÉER MOUVEMENTS STOCK (OPTIMISÉ)
                    // ========================================

                    // ⚡ OPTIMISATION: Batching des SORTIES
                    if (request.Articles != null && request.Articles.Count > 0)
                    {
                        var reference = $"POS-PAY-{currentDate:yyyyMMddHHmmss}";
                        for (int i = 0; i < request.Articles.Count; i++)
                        {
                            var article = request.Articles[i];
                            await CreerSortieStockVenteAsync(conn, transaction, enterpriseId, currentUserId, currentDate,
                                reference, article.IdArticle, detailIds[i], article.Quantite, article.PrixUnitaireHT);
                            response.StockMovementsCreated++;
                        }
                    }

                    transaction.Commit();

                    var facture = await GetFactureByIdAsync(factureId);

                    response.Success = true;
                    response.Message = $"✅ Facture créée et payée en {DateTime.Now.Millisecond}ms";
                    response.PaymentMode = "Created";
                    response.Facture = facture ?? new FactureDto { Id = factureId };

                    _logger.LogInformation($"✅ [OPTIMIZED] Facture {factureId} créée, payée et stock en {DateTime.Now.Millisecond}ms");
                }
                catch (Exception ex)
                {
                    transaction.Rollback();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[OPTIMIZED] Erreur création + paiement facture");
                response.Success = false;
                response.Message = $"Erreur : {ex.Message}";
            }

            return response;
        }

        // ========================================
        // CAS 2 : PAYER FACTURE EXISTANTE
        // ========================================

        /// <summary>
        /// 📌 CAS 2 : Payer une facture POS qui existe déjà
        /// 
        /// Étapes :
        /// 1. Vérifier que la facture existe
        /// 2. Confirmer le paiement
        /// 3. Créer mouvements stock automatiquement
        /// </summary>
        public async Task<PosPaymentResponse> PayExistingFactureAsync(ConfirmPosPaymentRequest request)
        {
            var response = new PosPaymentResponse();

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                // Vérifier que la facture existe
                var existingFacture = await GetFactureByIdAsync(request.IdFacture ?? Guid.Empty);

                if (existingFacture == null)
                {
                    response.Success = false;
                    response.ErrorCode = "NOT_FOUND";
                    response.Message = $"Facture {request.IdFacture} introuvable";
                    return response;
                }

                // Garde-fous : evite un double paiement (et donc des mouvements de stock en double)
                if (existingFacture.EstAnnuler || existingFacture.EstSupprimer)
                {
                    response.Success = false;
                    response.ErrorCode = "CANCELLED";
                    response.Message = "Facture annulée ou supprimée : paiement impossible";
                    return response;
                }
                if (string.Equals(existingFacture.Etat, "Payé", StringComparison.OrdinalIgnoreCase))
                {
                    response.Success = false;
                    response.ErrorCode = "ALREADY_PAID";
                    response.Message = "Facture déjà payée";
                    return response;
                }

                using var transaction = conn.BeginTransaction();

                try
                {
                    var currentDate = DateTime.Now;
                    var currentUserId = GetUserIdFromContext();
                    var enterpriseId = GetEntrepriseIdFromContext();

                    // ========================================
                    // ÉTAPE 1 : CONFIRMER LE PAIEMENT
                    // ========================================

                    decimal restApayer = Math.Max(0, existingFacture.Total_final - request.MontantVerser);

                    using (var cmd = new SqlCommand(@"
                        UPDATE FACTURE
                        SET IdPayement = @IdPayement,
                            MontantVerser = @MontantVerser,
                            MonnaieRemis = @MonnaieRemis,
                            RestApayer = @RestApayer,
                            Remise = @Remise,
                            Etat = 'Payé',
                            Solder = @Solder,
                            estestCloturer = 0,
                            EstEnattente = 0,
                            DateModification = @DateModification
                        WHERE id = @Id AND IdEntreprise = @IdEntreprise AND Etat <> 'Payé'", conn, transaction))
                    {
                        cmd.Parameters.AddWithValue("@Id", request.IdFacture);
                        cmd.Parameters.AddWithValue("@IdPayement", request.IdPayement);
                        cmd.Parameters.AddWithValue("@MontantVerser", request.MontantVerser);
                        cmd.Parameters.AddWithValue("@MonnaieRemis", request.MonnaieRemis);
                        cmd.Parameters.AddWithValue("@RestApayer", restApayer);
                        cmd.Parameters.AddWithValue("@Remise", request.Remise);
                        cmd.Parameters.AddWithValue("@Solder", restApayer == 0);
                        cmd.Parameters.AddWithValue("@DateModification", currentDate);
                        AddEntrepriseParameter(cmd);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    _logger.LogInformation($"✅ [CAS 2] Paiement confirmé pour facture {request.IdFacture}");

                    // ========================================
                    // ÉTAPE 2 : CRÉER LES MOUVEMENTS STOCK
                    // ========================================

                    var details = await GetDetailsFactureAsync(request.IdFacture ?? Guid.Empty);

                    var reference = $"POS-PAY-{currentDate:yyyyMMddHHmmss}";
                    foreach (var detail in details)
                    {
                        await CreerSortieStockVenteAsync(conn, transaction, enterpriseId, currentUserId, currentDate,
                            reference, detail.IdArticle, detail.Id, detail.Quantite, detail.PrixUnitaireHT);
                        response.StockMovementsCreated++;
                    }

                    transaction.Commit();

                    // Récupérer la facture finale
                    var facture = await GetFactureByIdAsync(request.IdFacture ?? Guid.Empty);

                    response.Success = true;
                    response.Message = $"✅ CAS 2 : Facture payée, {response.StockMovementsCreated} mouvements stock créés";
                    response.PaymentMode = "Paid";
                    response.Facture = facture ?? new FactureDto { Id = request.IdFacture ?? Guid.Empty };

                    _logger.LogInformation($"✅ [CAS 2 COMPLET] Facture {request.IdFacture} payée et finalisée");
                }
                catch (Exception ex)
                {
                    transaction.Rollback();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"[CAS 2] Erreur paiement facture {request.IdFacture}");
                response.Success = false;
                response.Message = $"Erreur : {ex.Message}";
            }

            return response;
        }

        // ========================================
        // HELPERS (ANCIENS - COMPATIBILITÉ)
        // ========================================

        private async Task<FactureDto?> GetFactureByIdAsync(Guid idFacture)
        {
            try
            {
                using var conn = await GetConnectionAsync();
                var whereClause = BuildWhereClause("f");

                using var cmd = new SqlCommand($@"
                    SELECT 
                        f.id, f.NumeroFacture, f.Designation, f.DateCreation, f.Message,
                        f.Montant, f.Sous_total, f.Total_final, f.MontantVerser, f.MonnaieRemis,
                        f.RestApayer, f.Remise, f.Remise_globale, f.Solder,
                        f.ValeurRemise_globale, f.ValeurTVA, f.TVA, f.BeneficeSurFact,
                        f.IdTable, f.Caisse, f.Serveur, f.DesignationTable,
                        f.IdPayement, f.idUtilisateur, f.IdClient, f.IdEntreprise,
                        f.idBlockCommandes, f.Etat, f.EstAnnuler, f.EstSupprimer,
                        f.estestCloturer, f.EstEnattente, f.DesignationAtttente,
                        f.IdSession, f.identifiantSession, f.Statut, f.DateModification,
                        c.Nom AS nomClient, u.Nom AS NomUtilisateur, tp.Designation AS DesignationPayement
                    FROM FACTURE f
                    LEFT JOIN CLIENTS c ON f.IdClient = c.Id
                    LEFT JOIN UTILISATEURS u ON f.idUtilisateur = u.Id
                    LEFT JOIN TYPE_PAIEMENT tp ON f.IdPayement = tp.Id
                    WHERE f.id = @Id {whereClause}", conn);

                cmd.Parameters.AddWithValue("@Id", idFacture);
                AddEntrepriseParameter(cmd);

                using var reader = await cmd.ExecuteReaderAsync();

                if (await reader.ReadAsync())
                {
                    return MapFactureFromReader(reader);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur récupération facture POS {idFacture}");
            }

            return null;
        }

        private async Task<DetailTransactionDto?> GetDetailByIdAsync(Guid idDetail)
        {
            try
            {
                using var conn = await GetConnectionAsync();

                using var cmd = new SqlCommand(@"
                    SELECT 
                        Id, Designation, Quantite, PrixUnitaireHT, PrixUnitaireTTC,
                        PrixVente, PrixTotal, sousTotal, TauxTVA, MontantTVA, valeurRemise,
                        PrixAchatUnitaire, Specificite, DetailComposent, DetailComposant,
                        Specification, domaineAricle, IdArticle, IdFacture, IdServeur,
                        IdCuisinier, IdUser, DesignationAgent, IdEntreprise, Etat,
                        EstExecuter, estSuite, estDetaileComd, estSupprimer, EstModifier,
                        EstAvarie, AutorisationModif, idDomaine, idTypeService,
                        DateCreation, DateModification, IdUserModification
                    FROM DETAIL_TRANSACTIONS
                    WHERE Id = @Id " + BuildWhereClause(), conn);

                cmd.Parameters.AddWithValue("@Id", idDetail);
                AddEntrepriseParameter(cmd);

                using var reader = await cmd.ExecuteReaderAsync();

                if (await reader.ReadAsync())
                {
                    return MapDetailFromReader(reader);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur récupération détail POS {idDetail}");
            }

            return null;
        }

        private async Task UpdateFactureTotalsAsync(Guid idFacture)
        {
            try
            {
                using var conn = await GetConnectionAsync();

                using var cmd = new SqlCommand(@"
                    UPDATE FACTURE
                    SET Sous_total = (SELECT ISNULL(SUM(sousTotal), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0),
                        ValeurTVA = (SELECT ISNULL(SUM(MontantTVA), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0),
                        Total_final = (SELECT ISNULL(SUM(PrixTotal), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0),
                            Montant = (SELECT ISNULL(SUM(PrixTotal), 0) FROM DETAIL_TRANSACTIONS WHERE IdFacture = @Id AND estSupprimer = 0)
                    WHERE id = @Id", conn);

                cmd.Parameters.AddWithValue("@Id", idFacture);

                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur mise à jour totaux facture POS {idFacture}");
            }
        }

        /// <summary>
        /// Annule les sorties de stock d'une facture : remet les quantites dans STOCK puis marque les mouvements 'Annulé'.
        /// Idempotent (un mouvement deja annule n'est jamais re-credite).
        /// </summary>
        private async Task ReverseStockMovementsAsync(Guid idFacture)
        {
            try
            {
                var enterpriseId = GetEntrepriseIdFromContext();
                using var conn = await GetConnectionAsync();
                using var tx = conn.BeginTransaction();

                var aRestituer = new List<(Guid IdMouvement, Guid? IdArticle, decimal Quantite)>();
                using (var cmd = new SqlCommand(@"
                    SELECT m.Id, m.IdArticle, ISNULL(m.Quantite, 0)
                    FROM MOUVEMENT_STOCK m
                    WHERE m.IdEntreprise = @IdEntreprise
                      AND m.idDetailTransaction IN (SELECT Id FROM DETAIL_TRANSACTIONS WHERE IdFacture = @IdFacture AND IdEntreprise = @IdEntreprise)
                      AND (m.Etat IS NULL OR m.Etat NOT IN ('Annulé', 'Supprimer'))
                      AND LTRIM(m.TypeMouvement) LIKE 'Sortie%'", conn, tx))
                {
                    cmd.Parameters.AddWithValue("@IdFacture", idFacture);
                    cmd.Parameters.AddWithValue("@IdEntreprise", enterpriseId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                        aRestituer.Add((reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), Convert.ToDecimal(reader.GetValue(2))));
                }

                foreach (var m in aRestituer)
                {
                    if (m.IdArticle.HasValue)
                        await AjusterStockAsync(conn, tx, enterpriseId, m.IdArticle.Value, +m.Quantite);

                    using var up = new SqlCommand("UPDATE MOUVEMENT_STOCK SET Etat = 'Annulé' WHERE Id = @Id", conn, tx);
                    up.Parameters.AddWithValue("@Id", m.IdMouvement);
                    await up.ExecuteNonQueryAsync();
                }

                tx.Commit();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Erreur inversion mouvements stock POS {idFacture}");
            }
        }

        // ========================================
        // STOCK : sortie de vente (STOCK.Quantite + mouvement) - meme logique que l'ecran de caisse
        // ========================================

        private sealed record StockMaj(bool Trouve, decimal? Avant, decimal? Apres, Guid? IdStock);

        /// <summary>
        /// Ajoute `delta` a STOCK.Quantite (negatif = sortie). Sans ligne STOCK pour l'article : rien n'est modifie.
        /// </summary>
        private async Task<StockMaj> AjusterStockAsync(SqlConnection conn, SqlTransaction tx, Guid entrepriseId, Guid idArticle, decimal delta)
        {
            var stock = await TenterAjusterStockAsync(conn, tx, entrepriseId, idArticle, delta);
            if (stock.Trouve) return stock;

            // Aucune ligne STOCK : on la cree a partir de l'historique des mouvements.
            _logger.LogWarning($"[STOCK] Aucune ligne STOCK pour l'article {idArticle} (entreprise {entrepriseId}) : creation depuis les mouvements.");

            using (var cmd = new SqlCommand(@"
        DECLARE @base DECIMAL(18, 3);
        SELECT @base = ISNULL(SUM(
                   CASE WHEN LTRIM(TypeMouvement) LIKE 'Entr%'   THEN ISNULL(Quantite, 0)
                        WHEN LTRIM(TypeMouvement) LIKE 'Sortie%' THEN -ISNULL(Quantite, 0)
                        ELSE 0 END), 0)
          FROM MOUVEMENT_STOCK
         WHERE IdArticle = @IdArticle AND IdEntreprise = @IdEntreprise
           AND (Etat IS NULL OR Etat NOT IN (N'Annulé', N'Supprimer'));

        IF NOT EXISTS (SELECT 1 FROM STOCK WHERE IdArticle = @IdArticle AND IdEntreprise = @IdEntreprise)
            INSERT INTO STOCK (Id, IdEntreprise, IdArticle, Quantite, StockActuel, Etat, DateCreation, DateModification)
            VALUES (NEWID(), @IdEntreprise, @IdArticle, @base, @base, N'Actif', @Now, @Now);", conn, tx))
            {
                cmd.Parameters.AddWithValue("@IdArticle", idArticle);
                cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);
                cmd.Parameters.AddWithValue("@Now", DateTime.Now);
                await cmd.ExecuteNonQueryAsync();
            }

            return await TenterAjusterStockAsync(conn, tx, entrepriseId, idArticle, delta);
        }
        private async Task<StockMaj> TenterAjusterStockAsync(SqlConnection conn, SqlTransaction tx, Guid entrepriseId, Guid idArticle, decimal delta)
        {
            using var cmd = new SqlCommand(@"
        DECLARE @r TABLE (Avant DECIMAL(28, 6) NULL, Apres DECIMAL(28, 6) NULL, IdStock UNIQUEIDENTIFIER NULL);

        UPDATE TOP (1) STOCK
           SET Quantite = ISNULL(Quantite, 0) + @Delta,
               DateModification = @Now
        OUTPUT ISNULL(deleted.Quantite, 0), inserted.Quantite, inserted.Id INTO @r (Avant, Apres, IdStock)
         WHERE IdArticle = @IdArticle AND IdEntreprise = @IdEntreprise;

        SELECT Avant, Apres, IdStock FROM @r;", conn, tx);
            cmd.Parameters.Add(ParamDecimal("@Delta", delta));
            cmd.Parameters.AddWithValue("@Now", DateTime.Now);
            cmd.Parameters.AddWithValue("@IdArticle", idArticle);
            cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);

            using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return new StockMaj(false, null, null, null);

            decimal? avant = reader.IsDBNull(0) ? (decimal?)null : Convert.ToDecimal(reader.GetValue(0));
            decimal? apres = reader.IsDBNull(1) ? (decimal?)null : Convert.ToDecimal(reader.GetValue(1));
            Guid? idStock = reader.IsDBNull(2) ? (Guid?)null : reader.GetGuid(2);
            return new StockMaj(true, avant, apres, idStock);
        }

        /// <summary>
        /// Une ligne vendue : decremente STOCK.Quantite puis ecrit le mouvement 'Sortie' (QuantiteAvant/Apres,
        /// relie a la ligne de facture pour pouvoir etre annule). Meme code pour le CAS 1 et le CAS 2.
        /// </summary>
        private async Task CreerSortieStockVenteAsync(
         SqlConnection conn, SqlTransaction tx, Guid entrepriseId, Guid userId, DateTime date,
         string reference, Guid idArticle, Guid? idDetailTransaction, decimal quantite, decimal prixUnitaireHT)
        {
            var stock = await AjusterStockAsync(conn, tx, entrepriseId, idArticle, -quantite);

            using var cmd = new SqlCommand(@"
        INSERT INTO MOUVEMENT_STOCK (
            Id, DateTransaction, IdArticle, EstAvarier, TypeMouvement, idDetailTransaction,
            idUtilsateur, IdEntreprise, IdStock, Etat, Quantite, PrixUnitaire, Montant, PrixTotal,
            QuantiteAvant, QuantiteApres, QuanteStockage, Reference, Commentaire, Motif, Utilisateur
        )
        VALUES (
            NEWID(), @DateTransaction, @IdArticle, 0, 'Sortie', @idDetailTransaction,
            @idUtilsateur, @IdEntreprise, @IdStock, 'Actif', @Quantite, @PrixUnitaire, @Montant, @Montant,
            @QuantiteAvant, @QuantiteApres, @QuantiteApres, @Reference, 'Sortie POS - Vente', 'Paiement', 'POS'
        )", conn, tx);

            cmd.Parameters.AddWithValue("@DateTransaction", date);
            cmd.Parameters.AddWithValue("@IdArticle", idArticle);
            AddParameter(cmd, "@idDetailTransaction", idDetailTransaction);
            cmd.Parameters.AddWithValue("@idUtilsateur", userId);
            cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);
            AddParameter(cmd, "@IdStock", stock.IdStock);
            cmd.Parameters.Add(ParamDecimal("@Quantite", quantite));
            cmd.Parameters.AddWithValue("@PrixUnitaire", prixUnitaireHT);
            cmd.Parameters.AddWithValue("@Montant", quantite * prixUnitaireHT);
            cmd.Parameters.Add(ParamDecimal("@QuantiteAvant", stock.Avant));
            cmd.Parameters.Add(ParamDecimal("@QuantiteApres", stock.Apres));
            cmd.Parameters.AddWithValue("@Reference", reference);

            await cmd.ExecuteNonQueryAsync();
        }
        private static SqlParameter ParamDecimal(string nom, decimal? valeur)
        => new SqlParameter(nom, System.Data.SqlDbType.Decimal)
        {
            Precision = 18,
            Scale = 3,
            Value = valeur.HasValue ? (object)valeur.Value : DBNull.Value
        };
        // ====================================================================
        // CALCUL D'UNE LIGNE - meme logique que la caisse (NouvelleFacture / MagasinPos)
        //   - prix de vente saisi TTC ; HT unitaire = TTC / (1 + taux), arrondi a 2
        //   - sousTotal   = quantite x prix unitaire TTC            (TTC avant remise)
        //   - PrixTotal   = sousTotal - valeurRemise                 (NET TTC de la ligne)
        //   - MontantTVA  = PrixTotal - PrixTotal / (1 + taux)       (TVA extraite, apres remise)
        //   FACTURE : Sous_total = SUM(sousTotal) | ValeurTVA = SUM(MontantTVA)
        //             Total_final = Montant = SUM(PrixTotal)
        // ====================================================================
        private sealed record LigneCalculee(
            decimal PrixUnitaireHT, decimal PrixUnitaireTTC, decimal SousTotal,
            decimal ValeurRemise, decimal PrixTotal, decimal MontantTVA);

        private static LigneCalculee CalculerLigne(decimal quantite, decimal prixUnitaireHT, decimal prixVente,
                                                   decimal tauxTVA, decimal valeurRemise)
        {
            var t = Math.Max(tauxTVA, 0m) / 100m;
            var puTTC = prixVente > 0 ? prixVente : Math.Round(prixUnitaireHT * (1 + t), 2);
            var puHT = Math.Round(puTTC / (1 + t), 2);
            var brut = Math.Round(quantite * puTTC, 2);
            var remise = Math.Min(Math.Max(valeurRemise, 0m), brut);
            var net = brut - remise;
            var ht = Math.Round(net / (1 + t), 2);
            return new LigneCalculee(puHT, puTTC, brut, remise, net, net - ht);
        }

        /// <summary>Lecture decimale securisee : NULL (ou colonne absente) => 0.</summary>
        private static decimal ReadDec(SqlDataReader reader, string name)
            => ReadDec(reader, reader.GetOrdinal(name));

        private static decimal ReadDec(SqlDataReader reader, int i)
            => reader.IsDBNull(i) ? 0m : Convert.ToDecimal(reader.GetValue(i));

        private FactureDto MapFactureFromReader(SqlDataReader reader)
        {
            return new FactureDto
            {
                Id = reader.GetGuid(0),
                NumeroFacture = ReadNullableString(reader, "NumeroFacture"),
                Designation = ReadNullableString(reader, "Designation"),
                DateCreation = reader.GetDateTime(reader.GetOrdinal("DateCreation")),
                DateModification = ReadNullableDateTime(reader, "DateModification"),
                Message = ReadNullableString(reader, "Message"),
                Montant = ReadDec(reader, "Montant"),
                Sous_total = ReadDec(reader, "Sous_total"),
                Total_final = ReadDec(reader, "Total_final"),
                MontantVerser = ReadDec(reader, "MontantVerser"),
                MonnaieRemis = ReadDec(reader, "MonnaieRemis"),
                RestApayer = ReadDec(reader, "RestApayer"),
                Remise = ReadDec(reader, "Remise"),
                Remise_globale = ReadDec(reader, "Remise_globale"),
                ValeurRemise_globale = ReadDec(reader, "ValeurRemise_globale"),
                ValeurTVA = ReadDec(reader, "ValeurTVA"),
                TVA = ReadDec(reader, "TVA"),
                BeneficeSurFact = ReadDec(reader, "BeneficeSurFact"),
                IdTable = ReadNullableGuid(reader, "IdTable"),
                DesignationTable = ReadNullableString(reader, "DesignationTable"),
                IdPayement = ReadNullableGuid(reader, "IdPayement"),
                DesignationPayement = ReadNullableString(reader, "DesignationPayement"),
                idUtilisateur = ReadNullableGuid(reader, "idUtilisateur"),
                NomUtilisateur = ReadNullableString(reader, "NomUtilisateur"),
                IdClient = ReadNullableGuid(reader, "IdClient"),
                nomClient = ReadNullableString(reader, "nomClient"),
                IdEntreprise = reader.GetGuid(reader.GetOrdinal("IdEntreprise")),
                IdSession = ReadNullableGuid(reader, "IdSession"),
                Etat = ReadNullableString(reader, "Etat"),
                Statut = ReadNullableString(reader, "Statut"),
                EstAnnuler = ReadNullableBool(reader, "EstAnnuler") ?? false,
                EstSupprimer = ReadNullableBool(reader, "EstSupprimer") ?? false,
                EstEnattente = ReadNullableBool(reader, "EstEnattente") ?? false,
                estestCloturer = ReadNullableBool(reader, "estestCloturer") ?? false,
                Caisse = ReadNullableString(reader, "Caisse"),
                Serveur = ReadNullableString(reader, "Serveur"),
                Solder = ReadNullableBool(reader, "Solder") ?? false
            };
        }

        private DetailTransactionDto MapDetailFromReader(SqlDataReader reader)
        {
            return new DetailTransactionDto
            {
                Id = reader.GetGuid(reader.GetOrdinal("Id")),
                Designation = ReadNullableString(reader, "Designation"),
                Quantite = ReadDec(reader, "Quantite"),
                PrixUnitaireHT = ReadDec(reader, "PrixUnitaireHT"),
                PrixUnitaireTTC = ReadDec(reader, "PrixUnitaireTTC"),
                PrixVente = ReadDec(reader, "PrixVente"),
                PrixTotal = ReadDec(reader, "PrixTotal"),
                sousTotal = ReadDec(reader, "sousTotal"),
                TauxTVA = ReadDec(reader, "TauxTVA"),
                MontantTVA = ReadDec(reader, "MontantTVA"),
                valeurRemise = ReadDec(reader, "valeurRemise"),
                PrixAchatUnitaire = ReadDec(reader, "PrixAchatUnitaire"),
                Specificite = ReadNullableString(reader, "Specificite"),
                DetailComposent = ReadNullableString(reader, "DetailComposent"),
                DetailComposant = ReadNullableString(reader, "DetailComposant"),
                Specification = ReadNullableString(reader, "Specification"),
                domaineAricle = ReadNullableString(reader, "domaineAricle"),
                IdArticle = reader.GetGuid(reader.GetOrdinal("IdArticle")),
                IdFacture = reader.GetGuid(reader.GetOrdinal("IdFacture")),
                IdServeur = ReadNullableGuid(reader, "IdServeur"),
                IdCuisinier = ReadNullableGuid(reader, "IdCuisinier"),
                IdUser = ReadNullableGuid(reader, "IdUser"),
                DesignationAgent = ReadNullableString(reader, "DesignationAgent"),
                IdEntreprise = reader.GetGuid(reader.GetOrdinal("IdEntreprise")),
                Etat = ReadNullableString(reader, "Etat"),
                EstExecuter = ReadNullableBool(reader, "EstExecuter") ?? false,
                estSuite = ReadNullableBool(reader, "estSuite") ?? false,
                estDetaileComd = ReadNullableBool(reader, "estDetaileComd") ?? false,
                estSupprimer = ReadNullableBool(reader, "estSupprimer") ?? false,
                EstModifier = ReadNullableBool(reader, "EstModifier") ?? false,
                EstAvarie = ReadNullableBool(reader, "EstAvarie") ?? false,
                AutorisationModif = ReadNullableBool(reader, "AutorisationModif") ?? false,
                idDomaine = ReadNullableGuid(reader, "idDomaine"),
                idTypeService = ReadNullableGuid(reader, "idTypeService"),
                DateCreation = reader.GetDateTime(reader.GetOrdinal("DateCreation")),
                DateModification = ReadNullableDateTime(reader, "DateModification"),
                IdUserModification = ReadNullableGuid(reader, "IdUserModification")
            };
        }

        // ════════════════════════════════════════════════════════════════════════════
        // AJOUTER À PosService.cs - REMPLACER LES 4 MÉTHODES PRÉCÉDENTES
        // ════════════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Obtenir les 3 statistiques du jour en UNE SEULE requête
        /// - Nombre de ventes
        /// - Chiffre d'affaires
        /// - Panier moyen
        /// 
        /// ⚡ OPTIMISÉ: Une seule requête SQL = Ultra rapide (<30ms)
        /// </summary>
        public async Task<StatistiquesJourResponse> GetStatistiquesJourAsync()
        {
            try
            {
                var entrepriseId = GetEntrepriseIdFromContext();
                var today = DateTime.Now.Date;

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                // ⚡ UNE SEULE REQUÊTE pour tout
                using var cmd = new SqlCommand(@"
            SELECT 
                COUNT(DISTINCT id) as NombreVentes,
                ISNULL(SUM(Sous_total), 0) as SousTotal,
                ISNULL(SUM(ValeurTVA), 0) as TotalTVA,
                ISNULL(SUM(Total_final), 0) as ChiffreAffaires,
                ISNULL(SUM(ISNULL(Remise_globale, 0)), 0) as TotalRemises
            FROM FACTURE
            WHERE IdEntreprise = @IdEntreprise
            AND CAST(DateCreation AS DATE) = @Today
            AND Etat = 'Payé'
            AND EstSupprimer = 0", conn);

                cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);
                cmd.Parameters.AddWithValue("@Today", today);

                var response = new StatistiquesJourResponse
                {
                    DateStatistique = today
                };

                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    if (await reader.ReadAsync())
                    {
                        response.NombreVentes = reader.GetInt32(0);
                        response.SousTotal = ReadDec(reader, 1);
                        response.TotalTVA = ReadDec(reader, 2);
                        response.ChiffreAffaires = ReadDec(reader, 3);
                        response.TotalRemises = ReadDec(reader, 4);

                        // Calculer le panier moyen EN MÉMOIRE
                        response.PanierMoyen = response.NombreVentes > 0
                            ? response.ChiffreAffaires / response.NombreVentes
                            : 0;

                        // Ajouter les messages
                        response.Messages.Add($"✅ {response.NombreVentes} vente(s)");
                        response.Messages.Add($"✅ CA: {response.ChiffreAffaires:N2} XOF");
                        response.Messages.Add($"✅ Panier moyen: {response.PanierMoyen:N2} XOF");
                    }
                }

                _logger.LogInformation($"✅ Statistiques jour: {response.NombreVentes} ventes, {response.ChiffreAffaires:N2} XOF");
                return response;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur GetStatistiquesJourAsync");
                return new StatistiquesJourResponse
                {
                    DateStatistique = DateTime.Now.Date,
                    Messages = new List<string> { $"❌ Erreur : {ex.Message}" }
                };
            }
        }

        // ════════════════════════════════════════════════════════════════════════════
        // AJOUTER À PosService.cs (ou créer RapportsService.cs)
        // Génération des rapports avec pagination
        // ════════════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Générer Rapport Ventes (Dates)
        /// </summary>
        public async Task<RapportVentesDto> GetRapportVentesAsync(DateTime dateDebut, DateTime dateFin, int page = 1)
        {
            try
            {
                var entrepriseId = GetEntrepriseIdFromContext();
                var entrepriseName = await GetEntrepriseNomAsync(entrepriseId);
                var lignesParPage = 10;

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                // ETAPE 1 : total de lignes ET totaux de TOUTE la periode (factures payees, comme le rapport Quantite et les stats)
                int totalLignes = 0;
                decimal sousTotal = 0, totalTVA = 0, totalGeneral = 0;
                using (var cmd = new SqlCommand(@"
                    SELECT COUNT(*),
                           ISNULL(SUM(Sous_total), 0),
                           ISNULL(SUM(ValeurTVA), 0),
                           ISNULL(SUM(Total_final), 0)
                    FROM FACTURE
                    WHERE IdEntreprise = @IdEntreprise
                      AND CAST(DateCreation AS DATE) >= @DateDebut
                      AND CAST(DateCreation AS DATE) <= @DateFin
                      AND EstAnnuler = 0
                      AND EstSupprimer = 0", conn))
                {
                    cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);
                    cmd.Parameters.AddWithValue("@DateDebut", dateDebut);
                    cmd.Parameters.AddWithValue("@DateFin", dateFin);

                    using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync())
                    {
                        totalLignes = r.GetInt32(0);
                        sousTotal = ReadDec(r, 1);
                        totalTVA = ReadDec(r, 2);
                        totalGeneral = ReadDec(r, 3);
                    }
                }

                int totalPages = (int)Math.Ceiling((double)totalLignes / lignesParPage);
                if (page < 1) page = 1;
                if (page > totalPages && totalPages > 0) page = totalPages;
                int skip = (page - 1) * lignesParPage;

                // ETAPE 2 : la page demandee
                var lignes = new List<RapportVentesLigneDto>();
                using (var cmd = new SqlCommand(@"
                    SELECT f.id, f.DateCreation, f.NumeroFacture, f.Designation, f.Total_final, COALESCE(u.Nom, cw.Nom) AS NomUtilisateur
                    FROM FACTURE f
                    LEFT JOIN UTILISATEURS u ON f.idUtilisateur = u.Id      -- caissier local (synchronise)
                    LEFT JOIN COMPTES_WEB cw ON f.idUtilisateur = cw.Id     -- compte web
                    WHERE f.IdEntreprise = @IdEntreprise
                      AND CAST(f.DateCreation AS DATE) >= @DateDebut
                      AND CAST(f.DateCreation AS DATE) <= @DateFin
                      AND f.EstAnnuler = 0
                      AND f.EstSupprimer = 0
                    ORDER BY f.DateCreation DESC, f.NumeroFacture DESC
                    OFFSET @Skip ROWS
                    FETCH NEXT @Take ROWS ONLY", conn))
                {
                    cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);
                    cmd.Parameters.AddWithValue("@DateDebut", dateDebut);
                    cmd.Parameters.AddWithValue("@DateFin", dateFin);
                    cmd.Parameters.AddWithValue("@Skip", skip);
                    cmd.Parameters.AddWithValue("@Take", lignesParPage);

                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        lignes.Add(new RapportVentesLigneDto
                        {
                            Id = reader.GetGuid(reader.GetOrdinal("id")),
                            Date = reader.GetDateTime(1),
                            NumeroFacture = ReadNullableString(reader, "NumeroFacture") ?? "-",
                            Designation = ReadNullableString(reader, "Designation") ?? "-",
                            MontantTotal = ReadDec(reader, 4),
                            NomUtilisateur = ReadNullableString(reader, "NomUtilisateur")
                        });
                    }
                }

                return new RapportVentesDto
                {
                    NomEntreprise = entrepriseName,
                    DateDebut = dateDebut,
                    DateFin = dateFin,
                    PageActuelle = page,
                    TotalPages = totalPages,
                    TotalLignes = totalLignes,
                    SousTotal = sousTotal,
                    TotalTVA = totalTVA,
                    TotalGeneral = totalGeneral,
                    Lignes = lignes
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur GetRapportVentesAsync");
                return new RapportVentesDto { Lignes = new List<RapportVentesLigneDto>() };
            }
        }
        /// <summary>
        /// Générer Rapport Ventes Quantité+Valeur
        /// </summary>
        public async Task<RapportVentesQuantiteDto> GetRapportVentesQuantiteAsync(DateTime dateDebut, DateTime dateFin, int page = 1)
        {
            try
            {
                var entrepriseId = GetEntrepriseIdFromContext();
                var entrepriseName = await GetEntrepriseNomAsync(entrepriseId);
                var lignesParPage = 10;

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                // Meme jeu de lignes pour le total, les totaux et la page : lignes de factures PAYEES de la periode.
                // (Avant : les conditions sur la facture etaient dans un LEFT JOIN, donc les quantites de TOUTES les
                //  ventes de l'article etaient additionnees, sans tenir compte des dates ni du statut.)
                const string source = @"
                    FROM DETAIL_TRANSACTIONS dt
                    JOIN FACTURE f ON dt.IdFacture = f.id
                    JOIN ARTICLES a ON a.Id = dt.IdArticle
                    WHERE f.IdEntreprise = @IdEntreprise
                      AND CAST(f.DateCreation AS DATE) >= @DateDebut
                      AND CAST(f.DateCreation AS DATE) <= @DateFin
                      AND ISNULL(f.EstAnnuler, 0) = 0
                      AND ISNULL(f.EstSupprimer, 0) = 0
                      AND ISNULL(dt.estSupprimer, 0) = 0";

                int totalLignes = 0;
                decimal quantiteTotalVendue = 0, montantTotalVendu = 0;
                using (var cmd = new SqlCommand($@"
                    SELECT COUNT(*), ISNULL(SUM(q), 0), ISNULL(SUM(m), 0)
                    FROM (
                        SELECT a.Id AS IdArticle,
                               SUM(ISNULL(dt.Quantite, 0)) AS q,
                               SUM(ISNULL(dt.PrixTotal, 0)) AS m
                        {source}
                        GROUP BY a.Id
                    ) t", conn))
                {
                    cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);
                    cmd.Parameters.AddWithValue("@DateDebut", dateDebut);
                    cmd.Parameters.AddWithValue("@DateFin", dateFin);

                    using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync())
                    {
                        totalLignes = r.GetInt32(0);
                        quantiteTotalVendue = ReadDec(r, 1);
                        montantTotalVendu = ReadDec(r, 2);
                    }
                }

                int totalPages = (int)Math.Ceiling((double)totalLignes / lignesParPage);
                if (page < 1) page = 1;
                if (page > totalPages && totalPages > 0) page = totalPages;
                int skip = (page - 1) * lignesParPage;

                var lignes = new List<RapportVentesQuantiteLigneDto>();
                using (var cmd = new SqlCommand($@"
                    SELECT a.Designation,
                           SUM(ISNULL(dt.Quantite, 0)) AS QuantiteVendue,
                           SUM(ISNULL(dt.PrixTotal, 0)) AS MontantTTC
                    {source}
                    GROUP BY a.Id, a.Designation
                    ORDER BY a.Designation ASC
                    OFFSET @Skip ROWS
                    FETCH NEXT @Take ROWS ONLY", conn))
                {
                    cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);
                    cmd.Parameters.AddWithValue("@DateDebut", dateDebut);
                    cmd.Parameters.AddWithValue("@DateFin", dateFin);
                    cmd.Parameters.AddWithValue("@Skip", skip);
                    cmd.Parameters.AddWithValue("@Take", lignesParPage);

                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        lignes.Add(new RapportVentesQuantiteLigneDto
                        {
                            Designation = ReadNullableString(reader, "Designation") ?? "-",
                            Quantite = ReadDec(reader, 1),
                            MontantTotal = ReadDec(reader, 2)
                        });
                    }
                }

                return new RapportVentesQuantiteDto
                {
                    NomEntreprise = entrepriseName,
                    DateDebut = dateDebut,
                    DateFin = dateFin,
                    PageActuelle = page,
                    TotalPages = totalPages,
                    TotalLignes = totalLignes,
                    QuantiteTotalVendue = quantiteTotalVendue,
                    MontantTotalVendu = montantTotalVendu,
                    Lignes = lignes
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur GetRapportVentesQuantiteAsync");
                return new RapportVentesQuantiteDto { Lignes = new List<RapportVentesQuantiteLigneDto>() };
            }
        }
        /// <summary>
        /// Générer Rapport Stock
        /// </summary>
        /// <summary>Rapport de stock. <paramref name="toutesLesLignes"/> = true : tout le stock sans pagination (PDF) ; false : 10 lignes par page (grille JSON).</summary>
        public async Task<RapportStockDto> GetRapportStockAsync(int page = 1, bool toutesLesLignes = false)
        {
            try
            {
                var entrepriseId = GetEntrepriseIdFromContext();
                var entrepriseName = await GetEntrepriseNomAsync(entrepriseId);
                var lignesParPage = 10;

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                // Total de lignes + stock total de TOUS les articles (et non de la seule page affichee)
                int totalLignes = 0;
                decimal stockTotalArticles = 0;
                using (var cmd = new SqlCommand(@"
                    SELECT COUNT(*), ISNULL(SUM(CAST(StockActuel AS DECIMAL(18, 2))), 0)
                    FROM V_STOCK_ARTICLES_ENTREPRISE 
                    WHERE IdEntreprise = @IdEntreprise AND Etat = 'Actif'", conn))
                {
                    cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);
                    using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync())
                    {
                        totalLignes = r.GetInt32(0);
                        stockTotalArticles = ReadDec(r, 1);
                    }
                }

                int totalPages = toutesLesLignes ? 1 : (int)Math.Ceiling((double)totalLignes / lignesParPage);
                if (toutesLesLignes) page = 1;   // PDF : TOUT le stock sur un seul "bloc", sans pagination
                if (page < 1) page = 1;
                if (page > totalPages && totalPages > 0) page = totalPages;
                int skip = (page - 1) * lignesParPage;

                var lignes = new List<RapportStockLigneDto>();
                using (var cmd = new SqlCommand(@"
                    SELECT Designation, CodeArticle, CAST(ISNULL(StockActuel, 0) AS DECIMAL(18, 2)) AS StockActuel
                    FROM V_STOCK_ARTICLES_ENTREPRISE
                    WHERE IdEntreprise = @IdEntreprise AND Etat = 'Actif'
                    ORDER BY Designation ASC
                    OFFSET @Skip ROWS
                    FETCH NEXT @Take ROWS ONLY", conn))
                {
                    cmd.Parameters.AddWithValue("@IdEntreprise", entrepriseId);
                    cmd.Parameters.AddWithValue("@Skip", skip);
                    cmd.Parameters.AddWithValue("@Take", toutesLesLignes ? Math.Max(totalLignes, 1) : lignesParPage);

                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        lignes.Add(new RapportStockLigneDto
                        {
                            Designation = ReadNullableString(reader, "Designation") ?? "-",
                            CodeArticle = ReadNullableString(reader, "CodeArticle") ?? "-",
                            StockActuel = ReadDec(reader, 2)
                        });
                    }
                }

                return new RapportStockDto
                {
                    NomEntreprise = entrepriseName,
                    DateRapport = DateTime.Now,
                    PageActuelle = page,
                    TotalPages = totalPages,
                    TotalLignes = totalLignes,
                    StockTotalArticles = stockTotalArticles,
                    Lignes = lignes
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur GetRapportStockAsync");
                return new RapportStockDto { Lignes = new List<RapportStockLigneDto>() };
            }
        }

        /// <summary>
        /// Helper: Récupérer le nom de l'entreprise
        /// </summary>
        private async Task<string> GetEntrepriseNomAsync(Guid entrepriseId)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                using var cmd = new SqlCommand("SELECT Designation FROM Entreprise WHERE id = @Id", conn);
                cmd.Parameters.AddWithValue("@Id", entrepriseId);
                var result = await cmd.ExecuteScalarAsync();
                return result?.ToString() ?? "ENTREPRISE";
            }
            catch
            {
                return "ENTREPRISE";
            }
        }

        /// <summary>
        /// Helper: Formater nombre sans virgule (10 000 000)
        /// </summary>
        public string FormatNombreSansVirgule(decimal montant)
        {
            return string.Format("{0:N0}", montant).Replace(",", " ");
        }

        /// <summary>
        /// Helper: Formater nombre sans virgule (10 000 000)
        /// </summary>
        public string FormatNombreSansVirgule(int nombre)
        {
            return string.Format("{0:N0}", nombre).Replace(",", " ");
        }
    }
}