// Bundles v8 into one self-contained file: ../v8.html
const fs=require('fs');let h=fs.readFileSync('index.html','utf8');
h=h.replace(/<link rel="stylesheet" href="styles.css">/,()=>'<style>'+fs.readFileSync('styles.css','utf8')+'</style>');
h=h.replace(/<script src="([^"]+)"><\/script>/g,(m,f)=>'<script>'+fs.readFileSync(f,'utf8')+'</script>');
fs.writeFileSync('../v8.html',h);console.log('built',(h.length/1024).toFixed(0)+'KB');
