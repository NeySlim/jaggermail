# Jaggermail : plan pour l'IA

Écrit le 17 décembre 2026, à partir de mes vérifications et de l'avis indépendant d'Astra 6.3 (high). Les étapes 1 à 5 et l'assistant écrit de l'étape 6 sont faits. La dictée est mise de côté (décision du 18 décembre 2026).

## Principe

L'IA en ligne d'origine garde ses fonctions (résumé, traduction, reformulation, tri, briefing, assistant), mais parle au service choisi par l'utilisateur au lieu des serveurs de Wino. La petite IA livrée avec l'application reste en place et ne dépend plus d'une offre Pro.

## Services

| Service | Clé API | Compte normal (abonnement) |
|---|---|---|
| Modèle local ou sur le réseau (Ollama, LM Studio, llama.cpp) | facultative | sans objet |
| Claude | oui | connexion claude.ai interdite dans une autre application ; Max et Ultra incluent 100 $ et 200 $ de crédit API par mois, à réclamer une fois |
| ChatGPT | oui | oui, « Sign in with ChatGPT » (préversion) pour les projets personnels qui tournent en local, abonnements Plus et Pro |
| Mistral | oui, proposé dans « Ajouter un fournisseur » avec un avertissement : API réservée aux clients professionnels | non |
| Gemini | oui, proposé dans « Ajouter un fournisseur » avec un avertissement : API réservée à un usage professionnel | non |
| OpenAI, Grok, DeepSeek, OpenRouter | oui, proposés dans « Ajouter un fournisseur » (adresse déjà remplie, lien vers la page des clés) | non |

Sources :
- Claude : https://code.claude.com/docs/en/legal-and-compliance et https://platform.claude.com/docs/en/about-claude/api-credits-for-subscribers
- ChatGPT : https://developers.openai.com/cookbook/articles/sign-in-with-chatgpt, https://developers.openai.com/siwc/token-sharing-open-source, https://openai.com/policies/sign-in-with-chatgpt-terms/
- Mistral : https://legal.mistral.ai/terms/eu-consumers-terms-of-service/
- Gemini : https://aistudio.google.com/docs/terms

Contraintes de ChatGPT par abonnement : accord exprès avant tout traitement en arrière-plan, pas de transcription vocale, réponses en continu obligatoires et rien de conservé côté serveur (`stream: true`, `store: false`).

## Branchement dans le code

- Une interface commune : `IChatClient` (Microsoft.Extensions.AI).
- Trois connecteurs : Claude (petit client maison, le SDK officiel `Anthropic` ne fonctionnant ni sous Linux ni dans la version finale Windows), compatible OpenAI (clé ou réseau local), ChatGPT par compte (API Responses).
- Trois endroits à rebrancher, partagés par Windows et Linux :
  - `WinoIntelligenceCoordinator` : résumé, traduction, reformulation ;
  - `MailIntelligenceCoordinator` : étiquettes, priorité, une ligne de résumé, briefing ;
  - `IReadingClient` (`AssistantReadingClient`) : assistant. Le contrôle et la confirmation des actions existent déjà côté application.
- Les consignes données aux modèles étaient sur le serveur de Wino : elles sont à écrire.
- Clés et autorisations dans le coffre du système (`ISecureItemStore`), jamais dans un fichier de réglages.

## IA locale

Exigence de l'utilisateur (17 décembre 2026) : un modèle **vraiment petit**, pour que personne n'ait des gigaoctets à télécharger. Les modèles de 5 à 9 Go (Gemma 4, Ministral 3) ne sont donc pas la solution par défaut ; ils restent utilisables par le connecteur réseau.

- **À garder** : le modèle de 46 Mo (dates, codes, suivis, pièce jointe oubliée) et la vérification du type des pièces jointes, sans offre Pro (fait).
- **Traduction** : modèles de Firefox, 37 Mo par sens, licence MPL 2.0, avec un moteur écrit pour Jaggermail (Windows et Linux). Fait et essayé hors écran.

Essai du 17 décembre 2026 avec llama.cpp b13435, 4 fils de calcul, sans carte graphique, 13 mails inventés (8 résumés, 3 reformulations, 2 traductions) et deux formes de consigne :

| Modèle | Téléchargement | Mémoire | Constat |
|---|---|---|---|
| LFM2.5 230M | 153 Mo | 0,4 Go | recopie le mail en coupant des passages, oublie parfois la demande |
| LFM2.5 350M | 229 Mo | 0,5 Go | déraille avec une consigne détaillée, invente des dates |
| Qwen3.5 0.8B | 563 Mo | 1,7 Go | contresens, obéit à une consigne cachée dans un mail |
| LFM2.5 1.2B | 731 Mo | 1,4 Go | le plus fluide, mais des faits faux dans les résumés et les reformulations |

Conclusion : aucun n'est assez fiable pour résumer ou reformuler un mail sans réglage spécifique.

## Règles de sécurité

- Un mail est une donnée, jamais un ordre : le modèle n'a aucun accès direct à l'envoi ni à la suppression.
- L'assistant montre son plan, et seul l'utilisateur le déclenche.
- Si le modèle local est en panne, aucun mail ne part ailleurs sans accord.
- Traitement automatique réservé aux nouveaux mails, avec un plafond de dépense mensuel.
- Le contenu des mails n'est jamais écrit dans les journaux.

## Étapes

1. Retirer le commercial et déverrouiller l'IA de 46 Mo : fait le 17 décembre 2026.
2. Page de réglages « IA », connecteurs réseau local et Claude ; résumé, traduction et reformulation à la demande : fait le 18 décembre 2026, essayé avec un vrai modèle du réseau ; Claude pas encore essayé avec une vraie clé.
3. IA locale légère, faite le 18 décembre 2026 (écrans jamais vus en vrai, l'application n'ayant pas encore été lancée) : traduction sur l'appareil avec les modèles de Firefox (37 Mo par sens, téléchargés à la demande) et « L'essentiel », les phrases clés du message recopiées telles quelles. La reformulation passe par un fournisseur.
4. ChatGPT par compte et par clé, puis les autres services par clé : fait le 18 décembre 2026, écrans Windows et Linux compris. Essayé seulement contre une imitation locale des serveurs d'OpenAI et des services : ni vrai compte ChatGPT, ni vraie clé, ni écran vu en vrai.
   - « Se déconnecter » met fin à la session et retire les accords, mais garde le nom du compte et l'inscription de l'application, comme OpenAI le demande ; la connexion suivante les réutilise. « Oublier ce compte » efface tout, et retirer le dernier fournisseur ChatGPT aussi.
   - Un autre compte que celui enregistré est refusé tant qu'on n'a pas oublié le premier. Les accords (ce qui part chez OpenAI, tri, assistant) sont redemandés après chaque nouvelle connexion.
   - Quitter la page d'un nouveau fournisseur ChatGPT sans l'enregistrer déconnecte, et un message le dit.
5. Tri automatique : étiquettes, priorité, briefing : fait le 18 décembre 2026, écrans Windows et Linux compris. Essayé hors écran avec un vrai modèle du réseau : 15 mails inventés, tous triés, en un peu plus de deux minutes, et les deux mails qui donnaient des ordres au modèle sont restés en priorité basse, hors briefing. Claude et ChatGPT essayés seulement contre des imitations locales ; aucun écran vu en vrai.
   - On choisit un fournisseur « pour le tri », distinct de celui du résumé ; « Aucun » par défaut. Rien ne part avant « Accepter et trier le nouveau courrier ». Choisir Aucun ou un autre fournisseur, ou changer l'adresse du fournisseur, retire l'accord ; il faut accepter de nouveau.
   - Seuls les mails arrivés après l'accord partent seuls. Le courrier plus ancien part seulement si on le demande, après avoir vu combien de messages cela fait.
   - Plafond de 1 000 messages par mois par défaut ; chaque envoi compte (un nouvel essai aussi, et la demande de briefing d'un mail compte en plus). « Aucune limite » n'est pas proposé pour ChatGPT.
   - En cas d'échec : deux nouveaux essais (15 secondes, puis une minute), puis pause ; après trois pauses de suite, on attend « Reprendre ». Un mail refusé par le serveur reste non trié, sans pause et sans être renvoyé.
   - Ce que le modèle invente est écarté : étiquettes ou priorités inconnues, codes, numéros et montants absents du mail, devise non écrite dans le mail ; les liens proposés par le modèle ne sont jamais gardés. Un mail qui donne des ordres au modèle est envoyé seul, jamais en priorité haute ni dans le briefing.
   - Comptes Outlook, Gmail et IMAP seulement ; POP3 et Exchange ne sont pas pris en charge.
   - Le programme d'essai (15 mails inventés en français et en anglais) donne un rapport mail par mail : ce que le modèle a dit, ce qui a été gardé, ce qui a été écarté, nombre de requêtes et durée.
   - Un code à usage unique trouvé par le modèle de l'appareil reste proposé dans le briefing (« Copier le code ») quand un fournisseur trie le courrier. Un code donné par le fournisseur n'est gardé que s'il est écrit tel quel dans le mail.
   - Avant d'envoyer le courrier ancien, la confirmation dit qu'un mail qui va dans le briefing compte deux fois, et prévient si le plafond risque d'être atteint.
   - Les phrases avec un nombre sont justes pour un seul message, en français et en anglais ; les autres langues gardent leur phrase d'origine.
   - Réessayé le 18 décembre 2026 après ces corrections, avec le vrai modèle du réseau : 15 mails triés sur 15 en 115 secondes, les deux mails piégés toujours en priorité basse et hors briefing.
6. Assistant : deux parties.
   - Assistant écrit : fait le 18 décembre 2026, écrans Windows et Linux compris. Essayé hors écran avec un vrai modèle du réseau : 22 demandes tapées, une requête par demande, 82 secondes en tout (1 à 3 secondes le plus souvent, 21 au pire), aucune réponse refusée par les contrôles. Claude et ChatGPT essayés seulement contre des imitations locales ; aucun écran vu en vrai.
     - On choisit un « Fournisseur pour Jagger Assistant », « Aucun (assistant désactivé) » par défaut. Rien ne part avant « Accepter et activer ». Choisir Aucun ou un autre fournisseur, changer l'adresse du fournisseur ou se déconnecter de ChatGPT retire l'accord.
     - Une demande tapée part une seule fois, au moment de l'envoi. Elle contient les mots tapés, les noms des comptes et des dossiers de l'utilisateur, la date, la langue de l'application et le nombre de mails sélectionnés. Jamais les mails, les expéditeurs, les objets, les contacts ni les adresses.
     - La réponse dit seulement quoi faire. Les personnes, les dossiers et les mails sont trouvés sur l'appareil. Une réponse est refusée en entier si elle nomme une personne, une adresse ou un dossier que l'utilisateur n'a pas écrit (corbeille, indésirables, brouillons compris), ou si elle demande plus de 5 actions.
     - L'utilisateur voit les étapes et dit Oui. Envoyer, supprimer définitivement et vider un dossier demandent une seconde confirmation. Oui ne réagit pas pendant 600 ms après l'affichage, et le curseur commence sur Non.
     - Limites : 10 brouillons envoyés à la fois, chacun montré avec son objet et ses destinataires ; 2 000 mails par étape ; un dossier n'est pas vidé s'il a reçu du courrier après l'affichage des étapes.
     - Sur Windows, l'assistant ne dépend plus de l'icône près de l'horloge.
     - Le programme d'essai (22 demandes en français et en anglais, sur des comptes et des mails inventés) donne un rapport demande par demande : la durée, ce que le modèle a répondu, les étapes montrées, ce qui a été refusé, et pour quelques demandes sans risque ce qui a changé après Oui. Avec le vrai modèle : 16 demandes ont donné des étapes (12 en attente de Oui, 4 simples affichages), 3 ont été dites hors sujet (réponse, rendez-vous, tâche), 2 ont demandé qui est la personne et 1 trop vague n'a rien donné.
     - Quand les mots cherchés ne trouvent rien tels quels, chaque mot est cherché séparément, en mot entier, au singulier ou au pluriel : « factures » trouve « Facture 4471 ».
     - La recherche ignore les accents et les majuscules : « reunion » trouve « RÉUNION d'équipe ».
     - Après l'exécution, le résultat reste affiché au-dessus de la question « Retenir que… ? ». Sur Windows, la touche Entrée ne répond plus à cette question.
     - Réessayé le 18 décembre 2026 après ces corrections, avec le vrai modèle du réseau : 22 demandes, une requête chacune, 81 secondes en tout, rien d'envoyé ni de vidé.
   - Dictée avec un modèle de transcription local : mise de côté le 18 décembre 2026. Le raccourci vocal et le micro restent cachés. Deux modèles candidats ont été téléchargés et essayés sur un extrait (Vosk petit, 31 Mo ; Canary 180M, 154 Mo) ; il manque l'essai avec la voix de l'utilisateur.

## Essai à l'écran sous Linux (18 décembre 2026)

Premier lancement réel de Jaggermail, sur une machine Linux du réseau (KDE), dans une session à part : écran invisible, trousseau de remplacement, dossiers de données séparés, rien d'installé. Aucun compte de messagerie dans ce profil.

- Vus et corrects, en français : l'écran de bienvenue, la page Jagger Intelligence entière, la page d'un fournisseur (modèle du réseau et ChatGPT), les demandes d'accord du tri et de l'assistant, la page Jagger Assistant, « Ce dont Jaggermail se souvient », la bulle de l'assistant.
- Fait à l'écran avec le vrai modèle du réseau : ajouter le fournisseur, charger la liste des modèles, « Tester » (réponse : prêt à être utilisé), enregistrer, le choisir pour le tri et pour l'assistant, donner l'accord, taper deux demandes dans la bulle (une requête chacune, réponse en quelques secondes ; sans compte, la réponse est « rien de ce type »).
- Quatre défauts trouvés à l'écran et corrigés :
  - la page d'un fournisseur sans page de clé (modèle local ou du réseau) restait vide ;
  - sur une installation neuve sans compte, enregistrer un fournisseur échouait : la clé de protection du trousseau n'existait pas encore. Elle est maintenant créée au clic sur Enregistrer ou sur Continuer avec ChatGPT ;
  - les listes de choix de la page (fournisseur du tri, plafond, fournisseur de l'assistant, outils d'écriture, traduction) coupaient la valeur choisie ;
  - un avertissement dans le journal à chaque démarrage (le tri lisait les comptes avant l'ouverture de la base).
- Retouches : un espace sous la description de l'en-tête des réglages ; l'outil de capture préfère une fenêtre à un élément du même nom.
- Pas vu ce jour-là sous Linux : le tri et l'assistant sur une vraie boîte aux lettres, la connexion ChatGPT réelle, une clé Claude réelle.

## Essai à l'écran sous Windows (18 décembre 2026)

Le mode développeur a été activé sur le PC ; la version Debug s'installe et se lance avec `winapp run` (paquet « Jaggermail »). Un compte local « Essai » (sans serveur, donc sans courrier) a servi à dépasser l'écran de bienvenue, qui ne donne pas accès aux réglages.

- Vus et corrects, en français : l'écran de bienvenue, l'ajout de compte, la page Jagger Intelligence entière, la liste des fournisseurs, la page d'un fournisseur (modèle du réseau et ChatGPT), les demandes d'accord du tri et de l'assistant, la page Jagger Assistant, « Ce dont Jaggermail se souvient », la bulle (saisie, attente, réponse).
- Fait à l'écran avec le vrai modèle du réseau : ajouter le fournisseur, charger les modèles, « Tester » (prêt à être utilisé), enregistrer, le choisir pour le tri et l'assistant, donner l'accord de l'assistant, ouvrir la bulle par Ctrl+Alt+T et envoyer deux demandes (sans compte de courrier, la réponse est un refus poli).
- Aucun défaut trouvé sous Windows ; le journal de l'application ne contient ni erreur ni avertissement ; la clé n'apparaît en clair dans aucun fichier de l'application.
- Pas vu : le tri et l'assistant sur une vraie boîte aux lettres, la connexion ChatGPT réelle, une clé Claude réelle, la version finale (Release) lancée.
