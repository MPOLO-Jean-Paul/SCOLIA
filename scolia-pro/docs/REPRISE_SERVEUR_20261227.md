# Ne pas perdre les données lorsque le poste serveur est perdu

Ce lot complète la sauvegarde en ligne existante. Il ne déplace aucune donnée réelle et ne modifie
aucune configuration publique. Il ne contourne ni l'authentification ni la limite du matériel éteint.

## Préparer le sinistre

- Depuis le serveur, avec le compte du secrétariat : **Données → Sauvegarde en ligne**.
  Activer explicitement la sauvegarde, attendre une copie horodatée et vérifier la liste.
  La copie est un instantané SQLite cohérent, compressé, chiffré AES-GCM avec la clé de l'école ;
  le stockage distant R2 ne reçoit pas de données scolaires en clair.
- Le code de secours (14 groupes de quatre caractères) doit être conservé dans deux lieux sûrs,
  indépendants du téléphone et du compte Cloudflare. Ce code est indispensable à la récupération.
  Une copie portable exportée chiffrée, avec une phrase secrète indépendante, est un second secours. Les paramètres et clés propres au poste (jumelage, comptes API externes, cartes de secours) ne sont pas inclus.
- L'horodatage affiché mesure la dernière copie effectivement acceptée par le stockage,
  pas l'état actuel de toutes les saisies. Le délai par défaut est d'une heure en cas de changement,
  au moins une fois par jour. Une coupure repousse la copie. Plus de 26 h est signalé comme en retard.
  Une sauvegarde déjà effectuée ne contient pas les écritures ultérieures.

## Remplacer le téléphone

1. Si l'ancien serveur est disponible, arrêter les saisies, synchroniser les opérations en attente,
   réaliser et vérifier une dernière sauvegarde, puis arrêter et retirer l'ancien serveur.
   S'il est volé, signaler le vol. Il est impossible d'effacer à distance les données physiques
   d'un téléphone éteint ou déconnecté. Ne jamais remettre un ancien serveur en service.
2. Dans la console propriétaire protégée, faire créer une invitation de reprise de la **même école**.
   Son usage révoque l'ancien jeton central et celui de dépôt en ligne. Une invitation ordinaire
   ne doit pas être utilisée pour une reprise. Ne communiquer ni la phrase ni le code de secours à JP Services.
3. Sur un nouveau serveur SCOLIA vide, choisir **Reprendre un établissement existant** lors de
   l'assistant initial, même nom que l'école, aucun exemple, un compte de reprise provisoire.
   Le serveur ne s'enregistre pas automatiquement comme école neuve ; les écritures métier sont bloquées.
4. Dans Paramètres → Licence, saisir l'invitation de reprise, puis Données → Sauvegarde en ligne :
   choisir la copie la plus récente correcte et saisir le code de secours.
   Une archive chiffrée portable peut également être importée depuis une copie hors appareil
   (dans ce cas une invitation de reprise reste nécessaire pour renouveler l'autorité commerciale).
5. Dans les sauvegardes locales, choisir la copie récupérée/importée. Confirmer le code
   du compte provisoire et le retrait de l'ancien serveur.
   Le fichier préparé est contrôlé à part (identité, schéma/migrations, liaisons, intégrité);
   les données actuelles restent intactes jusqu'à la copie SQLite transactionnelle. Une sauvegarde
   avant restauration est conservée. Les anciennes empreintes de session sont renouvelées:
   reconnectez les utilisateurs avec leur compte dans la sauvegarde. Revérifiez les comptes,
   changements de codes/mots de passe, droits, dernier reçu, opérations restant à rapprocher et
   nouvelles autorisations de connexion. Réactivez et vérifiez la sauvegarde en ligne.

**Limites :** la reprise permet de retrouver la dernière copie validée, pas les écritures jamais
synchronisées/sauvegardées. Les opérations hors ligne avec une délégation de l'ancien serveur ne
sont pas rejouées aveuglément : reprendre uniquement après rapprochement des reçus/cotes.
Le jeton d'un serveur volé est refusé au prochain contrôle central qui échoue avec HTTP 401 ;
cela ne peut pas bloquer immédiatement sa base déconnectée. La connexion permanente nécessite
un serveur distinct réellement en fonctionnement. Aucun hébergement payant ou changement DNS
n'est réalisé dans ce lot.

Après import d’une archive portable sans invitation, la restauration locale reste possible, mais
l’enregistrement automatique d’une nouvelle école reste suspendu. Seule l’invitation de reprise
permet de rattacher le nouveau serveur à l’école existante. Une restauration crée une nouvelle
génération persistante : les opérations en attente de l’ancien cache sont déplacées vers la liste
de rapprochement (pas de renvoi automatique), leur contenu est conservé jusqu’à décision.

L'invitation de reprise fixe aussi la limite entre anciennes et nouvelles opérations dans la boîte
de dépôt Cloudflare. Les opérations antérieures restent chiffrées et conservées pour rapprochement,
ne sont plus acquittables par le nouveau serveur, et les nouveaux dépôts peuvent reprendre.
Tant que le service propriétaire ne confirme pas cette limite, le serveur de reprise suspend le dépôt
et la relève en ligne (les files locales restent disponibles). Le code de secours restaure l'instantané
de la base, pas les anciennes délégations du serveur perdu. Mettre à jour tous les appareils avant de
les reconnecter et contrôler les opérations locales non confirmées ; ne pas reconnecter un ancien
client non mis à jour en supposant que son ancien journal d'idempotence a été restauré.

Le serveur restauré refuse les écritures susceptibles d'être rejouées par une version cliente ancienne
qui ne présente pas la génération de restauration (la consultation reste disponible). Ce marqueur
n'est pas un secret ni un moyen d'authentification ; les droits, comptes et preuves d'appareil
continuent à être contrôlés. Le Worker propriétaire doit être validé et publié séparément pour
activer les nouveaux dépôts après sinistre. La version native seule ne déploie pas ce Worker.
