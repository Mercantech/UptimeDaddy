// Original SVGs from https://brand.github.com/GitHub_Logos.zip
import black from "../assets/GitHub_Invertocat_Black.svg";
import white from "../assets/GitHub_Invertocat_White.svg";

export default function GitHubMark() {
  return <picture aria-hidden="true">
    <source media="(prefers-color-scheme: dark)" srcSet={white}/>
    <img src={black} alt="" width="18" height="18"/>
  </picture>;
}
