# Cadre métier de l’autonomie SCOLIA Pro

## Parcours et autorités pendant la transition

Les clients Windows et Android conservent les comptes et les données historiques dans le cache SQLite protégé. L’adresse Cloudflare provient d’un jumelage approuvé pour le compte et l’appareil. Quand le serveur historique est indisponible, le client connaît déjà l’identifiant du compte et l’établissement. Il obtient un jeton d’appareil par signature P-256 et demande au serveur central de confirmer le mot de passe et le rôle. Cloudflare revérifie la révision des permissions et l’état du compte, de l’école et de l’appareil avant d’accepter. Les deux facteurs couvrent respectivement l’appareil et le titulaire. Le mot de passe reste soumis au compteur commun de D1.

En cas d’indisponibilité réseau, une session connue peut s’ouvrir avec le mot de passe vérifié localement. Un refus central reçu pour ce jumelage est conservé dans SQLite. Il suspend la reprise et interdit le repli hors ligne pour ce compte tant qu’une confirmation centrale n’a pas abouti. Une révocation distante pendant une coupure devient observable quand le serveur redevient joignable. Une édition Windows Store cliente et un client Android démarrent sur leur cache existant même si leur liaison historique a expiré.

Les sections centrales se gèrent depuis Configuration, Sections, Sections centrales. Une création, une modification ou une désactivation alimente la file locale. Les éditions des sections historiques suivent leur circuit habituel. Un site doit définir la source d’autorité de chaque module avant migration. La même opération ne doit jamais être validée par deux autorités.

## Périmètre métier

L’inventaire prend pour référence les entités de `ScoliaDbContext`, les règles des services de `Scolia.Application` et les permissions appliquées aux routes de l’API existante.

| Module | État central | Transactions, droits et données requis |
|---|---|---|
| Établissement et paramètres | Identité de l’école et isolation dans D1 | Reprendre le profil, la gouvernance, le type d’institution, les règles de gestion, la devise, les formats et les documents privés. |
| Utilisateurs, permissions et appareils | Approbation, révocation, jeton d’appareil, confirmation du titulaire | Importer les identités en préservant leurs identifiants. Appliquer les permissions par action et par périmètre, y compris comptes élèves et affectations. |
| Années et périodes | Création centrale et file SQLite, lecture par révision | L’année et ses périodes sont validées ensemble. La première année courante n’écrase aucune année active. Migrer la reconfiguration, le changement d’année courante et la clôture avec les inscriptions et les échéances. |
| Sections et options | Lecture et écritures confirmées, réplique et file SQLite | Préserver la révision de départ, l’unicité du code, la désactivation et les relations. Arbitrer les conflits d’édition. |
| Cycles, filières, promotions et classes | Projection en lecture des promotions | Migrer structures et règles LMD, politiques de frais par cycle, niveaux, capacités, programmes et contraintes institutionnelles. |
| Apprenants, dossiers et inscriptions | Autorité historique | Garder l’unicité des matricules et inscriptions selon les règles existantes. Valider l’année, la classe et les transferts atomiquement. Isoler les pièces justifiant le dossier. |
| Frais, échéances et exemptions | Autorité historique | Calculer à partir des nombres exacts et du calendrier métier, vérifier catégories, allocations et remises. Contrôler les droits de remise et de configuration. |
| Paiements, reçus, dépenses et clôtures | Autorité historique | Valider l’autorisation, le solde, la devise, l’affectation des montants, les numéros et le journal dans une transaction. Conserver une clé stable par paiement et invalider le doublon sémantique. |
| Enseignants, autres agents et paie | Autorité historique | Séparer profil, affectations, pointage, justificatifs et paie. Limiter l’accès aux données personnelles et financières. |
| Présences, absences et retards | Autorité historique | Lier au calendrier, aux inscriptions et aux affectations, conserver historique et corrections. |
| Discipline | Autorité historique | Contrôler le motif, la portée de la décision, les dates, textes réglementaires et droits d’accès. |
| Cours, notes et résultats | Autorité historique | Affectations, échelles, contrôle d’accès par enseignant, périodes verrouillées, calculs et publication, espace personnel étudiant. |
| Délibérations | Autorité historique | Valider l’affectation des jurys, le verrouillage, les décisions et les règles distinctes EPST, LMD et ITM. |
| Notifications | Autorité historique | Destinataires autorisés, distribution, déduplication et état de lecture par compte. |
| Tableaux de bord et statistiques | Autorité historique | Projections calculées depuis les écritures confirmées dans le périmètre courant. |
| Licences | Autorité historique | Vérifier l’édition, le droit d’écriture, l’état de la licence et le périmètre des appareils. |

## Contrat d’un module synchronisé

1. Définir les clés de l’établissement, les relations et les contraintes de validation en D1. Vérifier leurs équivalents dans le modèle existant.
2. Conserver la mutation locale chiffrée avec une clé d’opération stable, le périmètre du compte et de l’appareil, et la révision attendue.
3. Vérifier côté serveur l’identité, la permission métier, l’origine de l’opération et ses préconditions. Engager l’écriture, le résultat idempotent et le journal de changement dans la même transaction. En cas de rejet, conserver les éléments nécessaires à la résolution.
4. Appliquer les pages par révision dans SQLite de manière atomique avec leur curseur. Si un accusé est perdu, retransmettre avec la même clé. Vérifier la révision de la copie avant édition et séparer état confirmé, conflit et écriture en attente.
5. Au changement de droits, invalider les projections devenues interdites et suspendre les opérations concernées. Les files durables doivent rester récupérables sans être affichées ni transmises à un autre compte.
6. Tester avec deux écoles, deux appareils, redémarrage hors ligne, révocation, concurrence, perte d’accusé et interruptions pendant chaque écriture.

## Migration de l’autorité

Comparer d’abord les sauvegardes restaurées dans un environnement isolé, avec données fictives pour la recette. Associer les identifiants historiques aux identifiants centraux avant d’importer les relations. Comparer les nombres de lignes, les références, les totaux par devise et la continuité de la numérotation. Prévoir pour chaque module un point de reprise, un contrôle des écritures en attente et une restauration testée. Le passage de l’autorité historique à Cloudflare requiert un gel des écritures du module, la prise en compte de la dernière révision acceptée et une vérification de l’état des clients. Un retour arrière doit reprendre les opérations confirmées depuis le point de bascule, sans réutilisation de numéros de reçus.

La recette du paiement exige un reçu définitif unique après engagement D1, y compris après perte d’accusé et après reprise par un second appareil. Préserver les règles actuelles des services financiers et interdire toute confirmation à partir d’un dépôt de messages ou d’une copie hors ligne.

### Règles financières à reprendre dans les transactions

Les règles de référence résident dans `PaymentService.CreateAsync`, `PaymentService.CancelAsync`, `PaymentAllocator.Months`, `AccountService`, `CashLock` et `Money`. Une prévisualisation locale peut estimer la dette et la répartition. La transaction centrale doit recalculer le plan depuis les écritures confirmées et rejeter une sélection dont le total a changé.

- Exiger le droit d’encaissement et une inscription de l’école et de l’année ouvertes. Vérifier que la date n’est ni future ni bloquée par une clôture. Pour une méthode autre que les espèces, exiger une référence.
- Reprendre les règles de montants entiers et l’imputation des paiements partiels sur les frais sélectionnés par ancienneté. Chaque allocation doit référencer la dette correspondante. La somme engagée doit égaler le total du reçu.
- Réserver en transaction le compteur des reçus et conserver les informations du payeur utilisées à l’impression. Les corrections ultérieures du dossier ne doivent pas réécrire un reçu existant.
- Rejoindre un reçu valide déjà enregistré avec la même clé et le même contenu. Une référence initialement utilisée pour un autre encaissement ou annulée ne doit pas produire de nouveau reçu.
- Journaliser et engager l’encaissement, les allocations et le reçu avant confirmation au client. Traiter une annulation selon les droits, le motif et les règles de clôture. Préserver le justificatif et la numérotation.
