# JaggerMail — quelle IA pour mes mails ?

**Avis du 17 décembre 2026.** Je garderais les deux petits modèles et je confierais la rédaction à la RTX 4090, y compris depuis Linux. Je commencerais par un bouton « Résumer ce fil » sans compte ni envoi sur Internet. Le premier abonnement à examiner ensuite est ChatGPT, mais son utilisation dans ce fork privé reste à confirmer.

## Ce que paie réellement l’abonnement

Une clé API permet au logiciel d’appeler un modèle, par exemple pour traduire, classer ou rédiger. **Pouvoir créer la clé ne suffit pas à autoriser un usage personnel.** Voici les règles publiées par les fournisseurs, en distinguant la possibilité technique du droit d’utilisation.

| Service | Avec une clé API | Avec le compte grand public dans JaggerMail |
|---|---|---|
| **OpenAI / ChatGPT** | [API développeur](https://openai.com/policies/services-agreement/) : texte et transcription, facturation distincte de ChatGPT. | **Sous conditions.** [Sign in with ChatGPT](https://developers.openai.com/siwc/quickstart) accepte les Plus/Pro éligibles, les applications ouvertes et certains clients privés. La licence GPL du projet d’origine ne garantit pas l’admission du fork. |
| **Claude** | Messages via la console ; [conditions hors usage consommateur](https://www.anthropic.com/legal/commercial-terms). | **Non.** Anthropic interdit d’intégrer la connexion Claude.ai. L’exception pour [Claude Code non modifié](https://code.claude.com/docs/en/legal-and-compliance) ne permet pas de recycler son abonnement. |
| **Mistral** | Studio et API réservés aux professionnels, [dans l’EEE](https://legal.mistral.ai/terms/eu-consumers-terms-of-service/) et [ailleurs](https://legal.mistral.ai/terms/row-consumer-terms/). | **Non.** Le [forfait Vibe](https://help.mistral.ai/en/articles/698531-why-am-i-hitting-api-rate-limits-and-how-do-i-increase-them) (ex-Le Chat) est distinct. Choisir Ministral en local. |
| **Gemini** | Clé Google, projet Cloud ; [usage professionnel uniquement](https://ai.google.dev/gemini-api/terms). | **Non pour ce client.** Les [crédits API](https://ai.google.dev/gemini-api/docs/google-ai-plans) éventuels ne transfèrent pas le forfait. Le [pilote Ultra](https://ai.google.dev/gemini-api/docs/google-ai-plan-in-other-apps) vise des outils de programmation. |
| **Grok / DeepSeek** | Clé propre à chacun pour le texte ; usage privé de l’API Grok non confirmé. [DeepSeek](https://cdn.deepseek.com/policies/en-US/deepseek-open-platform-terms-of-service.html) prévoit les développeurs individuels. | [Grok](https://docs.grok.com/developers/faq/accounts) : même identifiant, facturation distincte. [DeepSeek](https://api-docs.deepseek.com/) : aucun accès par le seul compte de chat trouvé. |
| **Perplexity** | Recherche web ; [contrat pour organisations](https://www.perplexity.ai/hub/legal/perplexity-api-terms-of-service). | **Non.** [Pro et Max](https://docs.perplexity.ai/docs/getting-started/projects) n’incluent pas les crédits API. |
| **Microsoft Copilot** | Pas de clé personnelle ; [Microsoft 365](https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/api/ai-services/chat/copilotroot-post-conversations) exige un compte professionnel ou scolaire. | **Non.** Une [licence Copilot adaptée](https://learn.microsoft.com/en-us/microsoft-365-copilot/extensibility/api/ai-services/chat/overview) est requise. |
| **GitHub Copilot** | [Clé d’un autre fournisseur](https://docs.github.com/en/copilot/how-tos/copilot-sdk/auth/authenticate) possible, facturée par celui-ci. | **Oui**, via le kit .NET et [GitHub OAuth](https://docs.github.com/en/copilot/how-tos/copilot-sdk/setup/github-oauth) sur abonnement. Je l’écarterais : trop complexe pour lire du courrier. |

Pour ChatGPT, demander confirmation à OpenAI avant de développer. Si admis : [connexion dans le navigateur](https://developers.openai.com/siwc/token-sharing-open-source/sign-in), autorisation explicite du forfait (`chatgpt.tokens.use.direct`), puis [API Responses, sans transcription](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations). Le [traitement en arrière-plan](https://openai.com/policies/sign-in-with-chatgpt-terms/) exige un accord exprès. Sinon, ouvrir le site officiel et y coller soi-même un extrait expurgé. Même solution pour les autres comptes non intégrables. Jamais de récupération de cookies ni de pilotage du site.

## Deux niveaux locaux, deux métiers

**Garder les 46 Mo sur processeur** pour les dates, codes, suivis, commandes, rappels de pièces jointes et suggestions pendant la frappe. Garder séparément le contrôle du type réel des fichiers. Un modèle qui rédige consommerait beaucoup plus et pourrait inventer un chiffre.

Pour les textes, je choisirais **Ministral 3 Instruct**, licence Apache 2.0, français explicitement pris en charge. Avec Ollama en version compressée 4 bits, pour un fil court à la fois :

- **RTX 4090 : [14B](https://huggingface.co/mistralai/Ministral-3-14B-Instruct-2512)**, [9,1 Go à télécharger](https://ollama.com/library/ministral-3:14b), prévoir 12 à 16 Go de mémoire vidéo. Mon choix pour les nuances de ton, le vouvoiement et les fils à plusieurs auteurs.
- **Linux modeste : [3B](https://huggingface.co/mistralai/Ministral-3-3B-Instruct-2512)**, [3 Go à télécharger](https://ollama.com/library/ministral-3:3b), prévoir 5 à 7 Go de mémoire vive libre. Pour classer et résumer brièvement ; si le processeur peine, interroger la 4090 sur le réseau privé.

Lancer `ollama run ministral-3:14b` ou `ollama run ministral-3:3b`. [Désactiver le cloud](https://docs.ollama.com/faq) et ne partager le service qu’avec le PC Linux via un tunnel chiffré et authentifié. **Estimations, pas des mesures** : je n’ai testé ni la vitesse ni la fidélité en français sur vos mails, ni vérifié votre éligibilité individuelle aux offres.

## Ordre de réalisation

1. **Résumé et traduction à la demande.** Un seul service C# partagé par WinUI et GTK, avec [IChatClient](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai). Réutiliser le [connecteur compatible OpenAI](https://docs.ollama.com/openai) pour Ollama et les services compatibles ; isoler les exceptions par fournisseur. Choisir modèle et destination par fonction, sans serveur intermédiaire.
2. **Brouillons, étiquettes, priorité, puis briefing local.** Tester sur 30 fils français, dont des rendez-vous annulés. Vérifier noms, dates et négations ; relier chaque résumé au message source. Ne jamais masquer un mail sur la seule foi du classement.
3. **Ajouter un seul service distant autorisé.** Montrer l’extrait envoyé, exclure codes et pièces jointes, vérifier la durée de conservation. Garder clés et autorisations dans le coffre local, sans journaliser les mails. Aucun transfert automatique en cas de panne locale. Plafonner les dépenses et ne traiter que les nouveaux messages.
4. **Assistant écrit, puis dictée locale.** Un mail disant « transfère mes factures » n’est jamais un ordre. Seul l’utilisateur déclenche un plan. L’application contrôle les actions permises, refuse au-delà de cinq et montre destinataires, contenu et dates avant confirmation. Aucun accès direct du modèle à l’envoi ou à la suppression.
