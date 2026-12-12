import coffee from "./assets/logo.png";
import consoleArt from "./assets/loginImage.png";
import "./daddy.css";

// The original illustrations have transparent margins. Each view is framed
// in CSS so the artwork, crown and coffee cup stay at their native proportions.
const views = {
  king: "/logo.png",
  coffee,
  peek: coffee,
  desk: consoleArt,
  wordmark: consoleArt,
};

export default function Daddy({ variant = "king", className = "", alt = "", priority = false }) {
  return <span className={("ud-daddy ud-daddy-" + variant + " " + className).trim()}>
    <img src={views[variant]} alt={alt} draggable="false" fetchpriority={priority ? "high" : "auto"}/>
  </span>;
}
