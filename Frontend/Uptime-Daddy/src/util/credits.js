// Samme videohilsen som i Discord-kommandoen /daddy-skudud.
export const DEV_YOUTUBE_URL = "https://youtu.be/Hbqz2iEZN10?t=248";

// Kilde til H5-bidragene: Produkt_Rapport_Uptime_Daddy.pdf.
export const REPORT_META = {
  title: "Uptime Daddy – Webbaseret Monitoreringssystem",
  delivered: "16. april 2026",
  school: "H5 på Mercantec",
  originalAuthors: ["Daniel Steenberg", "Kevin Nielsen", "Kim Mortensen"],
};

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
    reportNote: "Daniel byggede den første kontotjeneste med Go, GORM, PostgreSQL og bcrypt. Den fornyede adgangen, så brugerne kunne lade driftsoverblikket stå åbent hele dagen.",
  },
  {
    id: "worker",
    title: "Automatiske tjek",
    stack: "Ruby · Docker",
    description: "En Ruby-tjeneste henter listen over aktive tjek og sender blandt andet statuskoder og svartider tilbage via MQTT.",
    reportNote: "Kims første udgave kørte på en Raspberry Pi. Den brugte Faraday til API-kald og curl til at måle DNS-opslag, forbindelse, TLS, tid til første byte og samlet svartid.",
  },
  {
    id: "infra",
    title: "Server og netværk",
    stack: "Docker · Mosquitto · PostgreSQL · Ubuntu",
    description: "Mosquitto fordeler beskeder mellem tjenesterne, og PostgreSQL gemmer målingerne. Tjenesterne kan køre hver for sig i Docker.",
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
      { title: "Figuren og det visuelle udtryk", text: "Daniel skabte den grønne maskot med krone, overskæg og kaffe og gav UptimeDaddy sit genkendelige udtryk." },
      { title: "Fra målinger til grafer", text: "Han byggede genbrugelige React-komponenter med Semantic UI, gav hver monitor sin egen række og tegnede graferne med Recharts." },
      { title: "Det første login", text: "Daniel byggede login og fornyelse af sessioner i Go med GORM, bcrypt og JWT." },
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
      { title: "Fra API til database", text: "Kevin byggede API’et i ASP.NET Core med adgangskontrol og EF Core. Han sørgede for løbende kontrol af forbindelserne til databasen og MQTT." },
      { title: "Et prøvetjek på ti sekunder", text: "Med PingPreviewService og MqttService kunne brugerne teste en adresse, før de gemte den. Kevin og Kim delte arbejdet med Mosquitto." },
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
      { title: "Ét besøg pr. adresse", text: "Kim byggede HTTP-tjenesten i Ruby. Den kunne udføre flere tjek samtidig og samle gentagne forespørgsler til den samme adresse." },
      { title: "Forbindelsen til serveren", text: "Han satte Ubuntu, Docker og en automatisk SSH-tunnel op. Kim og Kevin delte arbejdet med Mosquitto." },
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
      { title: "Fra alarm til fælles overblik", text: "Mathias udbyggede platformen med en Discord-bot, en hændelseslog og værktøjer til at sammensætte offentlige statussider." },
      { title: "Nye versioner i drift", text: "Han sætter nye versioner i drift med Docker og vedligeholder tjenesterne på tværs af platformen." },
    ],
  },
];

export function getDeveloperBySlug(slug) {
  return DEVELOPERS.find(person => person.slug === slug);
}
