export const registryContentType = 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet';
export const registryLimit = 4 * 1024 * 1024;
export const registryVersion = 'SCOLIA REGISTRE 2';

export const registryHeaders = {
  PROMOTIONS: ['Code','Désignation','Section','Niveau','Année','Mensualité','Total annuel','Activation'],
  APPRENANTS: ['Matricule','Nom','Post-nom','Prénom','Sexe','Naissance','Lieu','Promotion','Parent / tuteur',
    'Contact 1','Contact 2','Inscription','Année','Statut','Adresse','Nationalité','Numéro permanent','Téléphone apprenant',
    'Courriel','Lien tuteur','Notes','Date de sortie','Motif de sortie','Réinscription'],
  CATEGORIES: ['Catégorie','Montant proposé','Échéance proposée','Active','Ordre'],
  FRAIS: ['Clé frais','Promotion','Type','Mois','Catégorie','Libellé','Montant dû','Échéance','Ordre'],
  PAIEMENTS: ['Clé reçu','N° reçu','Code de vérification','Matricule','Date','Montant payé','Mode','Référence',
    'Payeur','Téléphone du payeur','Observation','Caissier','Statut','Annulé le (UTC)','Annulé par','Motif'],
  AFFECTATIONS: ['Clé reçu','Clé frais','Montant affecté'],
};

export const balanceHeader = 'Solde à l’émission';
