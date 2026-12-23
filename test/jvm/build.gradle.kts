plugins { kotlin("jvm") version "2.0.21"; application }
repositories { maven("https://repo1.maven.org/maven2"); mavenCentral() }
sourceSets { main { kotlin.srcDirs("src"); kotlin.srcDir("../../android/app/src/main/java"); kotlin.include("**/Core.kt", "**/Teste.kt", "**/Celular.kt", "**/Par.kt", "**/Tv.kt") } }
application { mainClass.set("br.com.cometa.app.TesteKt") }
