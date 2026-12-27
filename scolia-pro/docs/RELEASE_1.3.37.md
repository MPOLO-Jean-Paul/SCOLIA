# SCOLIA Pro 1.3.37

- L’onglet Paiements ouvre le journal des encaissements : période, promotion, type de frais, totaux et exports. Le formulaire Encaisser reste disponible pour les nouvelles opérations.
- Le suivi mensuel permet de consulter les apprenants en ordre pour un mois et une promotion et de les exporter.
- Les catégories de frais prennent en charge les frais annuels répartis par mois scolaire et les frais fixes de une à cinq échéances, avec indication du montant par échéance et du total annuel.
- Accueil : accès direct aux paiements de la période, navigation sans rechargement du module actif, suggestions sans doublons, pagination adaptée aux petits écrans et aux grands caractères.

**Compatibilité serveur.** Les nouveaux filtres et échéanciers nécessitent un serveur compatible. Sur une API centrale ancienne, les fonctions non reconnues sont bloquées pour éviter des totaux ou écritures erronés. L’API centrale Next.js nécessite une mise à niveau distincte. Les contrôles de recette automatisés du candidat natif ont réussi ; la validation prolongée sur téléphone physique et serveur central réel reste distincte.
