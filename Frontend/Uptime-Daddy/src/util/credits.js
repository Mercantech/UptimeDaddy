// Samme videohilsen som i Discord-kommandoen /daddy-skudud.
export const DEV_YOUTUBE_URL = "https://youtu.be/Hbqz2iEZN10?t=248";

// Kilde til H5-bidragene: Produkt_Rapport_Uptime_Daddy.pdf.
export const REPORT_META = {
  title: "Uptime Daddy – Webbaseret Monitoreringssystem",
  delivered: "16. april 2026",
  school: "H5 på Mercantec",
  originalAuthors: ["Daniel Steenberg", "Kevin Nielsen", "Kim Mortensen"],
};

export const REPORT_HIGHLIGHTS = [
  {
    title: "Flere sprog, én måling",
    text: "Holdet brugte React til brugerfladen, Go til konti, C# til API’et og Ruby til målingerne. Hver del kunne køre for sig.",
  },
  {
    title: "Beskeder på tværs",
    text: "Mosquitto fordelte forespørgsler og svar via MQTT. Det gjorde det muligt at tilføje flere enheder til at udføre målinger.",
  },
  {
    title: "Det første login",
    text: "Go-tjenesten beskyttede adgangskoder med bcrypt. Den fornyede brugerens adgang, så overblikket kunne stå åbent hele dagen.",
  },
  {
    title: "Hvor gik tiden hen?",
    text: "Holdet målte DNS-opslag, forbindelse, TLS, tid til første byte og samlet svartid. Så kunne man se, hvor et langsomt svar opstod.",
  },
];

export const PLATFORM_PARTS = [
  {
    id: "frontend",
    title: "Driftsoverblik",
    stack: "React · Vite · Semantic UI · Recharts",
    description: "Her kan du følge dine tjenester, sammenligne svartider og gå fra en fejl til de målinger, der forklarer den.",
    reportNote: "Daniel delte den første brugerflade op i små genbrugelige komponenter med Atomic Design. Man kunne afprøve en adresse, før man gemte den.",
  },
  {
    id: "api",
    title: "API og målinger",
    stack: "C# · .NET · PostgreSQL · MQTT",
    description: "API’et kontrollerer adgang, sender anmodninger om tjek og gemmer svarene, så du kan følge udviklingen over tid.",
    reportNote: "Kevin delte API’et op i controllere og tjenester med EF Core til databasen. Det første prøvetjek ventede højst ti sekunder på et svar.",
  },
  {
    id: "service",
    title: "Konti og Discord",
    stack: "Go",
    description: "I dag logger du ind med Mercantec Auth. Discord-botten kan dele status direkte på teamets server.",
    reportNote: "Daniel byggede den oprindelige kontotjeneste med GORM, PostgreSQL og bcrypt. Den håndterede oprettelse, login og fornyelse af adgangen.",
  },
  {
    id: "worker",
    title: "Automatiske tjek",
    stack: "Ruby · Docker",
    description: "En Ruby-tjeneste henter listen over aktive tjek og sender blandt andet statuskoder og svartider tilbage via MQTT.",
    reportNote: "Kims første udgave kørte på en Raspberry Pi. Den brugte Faraday til API-kald og curl til at måle de enkelte trin i et HTTP-kald.",
  },
  {
    id: "infra",
    title: "Server og netværk",
    stack: "Docker · Mosquitto · PostgreSQL · Ubuntu",
    description: "Mosquitto fordeler beskeder mellem tjenesterne, og PostgreSQL gemmer målingerne.",
    reportNote: "Kim satte Ubuntu-serveren op med PostgreSQL og pgAdmin i Docker. En SSH-tunnel holdt forbindelsen til Raspberry Pi’en åben.",
  },
];

export const DEVELOPERS = [
  {
    slug: "daniel",
    name: "Daniel",
    github: "https://github.com/Danielsteenberg-bot",
    roles: ["Visuelt design", "Karakterdesign", "React", "Go"],
    partIds: ["frontend", "service"],
    tagline: "Visuelt design og frontend",
    thanks: "Tak, fordi du gav mig min krone, mit overskæg og min trofaste kaffekop.",
    shoutout: "Daniel skabte UptimeDaddy-figuren og stod for platformens visuelle design. Han byggede også størstedelen af det første dashboard og den oprindelige kontotjeneste i Go.",
    contributions: [
      "Gav hver monitor sin egen række og gjorde det muligt at teste en adresse, før den kom på listen.",
      "Delte brugerfladen op i genbrugelige React-komponenter med Semantic UI og tegnede graferne med Recharts.",
      "Byggede login og fornyelse af sessioner i Go med GORM, bcrypt og JWT.",
    ],
  },
  {
    slug: "kevin",
    name: "Kevin",
    github: "https://github.com/KevinNielsen00",
    roles: ["C#", ".NET", "PostgreSQL"],
    partIds: ["api"],
    tagline: "API og data",
    thanks: "Tak for at give hver måling en plads i historikken, så vi kan spore en fejl tilbage.",
    shoutout: "Kevin byggede API’et, der følger en måling hele vejen fra forespørgsel til historik. Når du åbner en monitor og ser gårsdagens svartider, er det hans arbejde med C# og PostgreSQL, du møder.",
    contributions: [
      "Byggede API’et i ASP.NET Core med adgangskontrol, EF Core og løbende kontrol af forbindelserne til databasen og MQTT.",
      "Forbandt prøvetjek og målinger via PingPreviewService og MqttService. Kevin og Kim delte arbejdet med Mosquitto.",
    ],
  },
  {
    slug: "kim",
    name: "Kim",
    github: "https://github.com/krixzy",
    roles: ["Ruby", "MQTT", "Raspberry Pi"],
    partIds: ["worker", "infra"],
    tagline: "Målinger og servere",
    thanks: "Tak for at få en lille Raspberry Pi til at holde øje med vores tjenester døgnet rundt.",
    shoutout: "Kim fik en Raspberry Pi til at besøge hjemmesider og måle, hvor lang tid hvert trin tog. Han satte også serveren op og sørgede for, at resultaterne nåede tilbage til API’et.",
    contributions: [
      "Byggede HTTP-tjenesten i Ruby med parallelle tjek og samlede gentagne forespørgsler til den samme adresse.",
      "Satte Ubuntu, Docker og en automatisk SSH-tunnel op. Kim og Kevin delte arbejdet med Mosquitto.",
    ],
  },
  {
    slug: "mathias",
    name: "Mathias",
    aliases: ["migs", "mags"],
    github: "https://github.com/MAGS-GH",
    roles: ["Discord", "Hændelser", "Docker"],
    partIds: ["frontend", "api", "service", "worker"],
    tagline: "Udvikling og drift",
    contributionTitle: "Videreudvikling efter H5",
    thanks: "Tak for at holde projektet i live efter H5 og få alarmerne helt ud på Discord.",
    shoutout: "Mathias overtog stafetten efter H5. Han byggede videre på de oprindelige målinger, så holdet kan følge en hændelse, få besked på Discord og dele status med dem, der er berørt.",
    contributions: [
      "Udbyggede platformen med Discord-bot, hændelseslog og værktøjer til at sammensætte offentlige statussider.",
      "Satte nye versioner i drift med Docker og vedligeholder tjenesterne på tværs af platformen.",
    ],
  },
];

export function getDeveloperBySlug(slug) {
  return DEVELOPERS.find(person => person.slug === slug);
}
